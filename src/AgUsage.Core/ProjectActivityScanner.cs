using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AgUsage.Core
{
    /// <summary>
    /// Lightweight, 100% read-only real-time monitor for active Antigravity projects and task progress.
    /// Accurately distinguishes actively executing projects from completed, waiting-for-user, or stopped sessions:
    ///   1) SQLite conversation DBs (.db / .db-wal + WAL header/tail signature): reads steps.status (CortexStepStatus:
    ///      1/2=RUNNING, 3=DONE, 4/5/6=ERROR/CANCELED, 9=WAITING), steps.step_payload or steps.data protobuf,
    ///      and trajectory_metadata_blob workspace URI.
    ///   2) Brain artifacts (task.md checklists &amp; transcript.jsonl tail): detects live steps, focus, workspace cwd,
    ///      checklist completion (N/N), and terminal assistant/notify_user turn-end markers (0 s stop lag).
    ///   3) Optional IDE state.vscdb trajectorySummaries: used strictly for workspace/title metadata (never fakes Running).
    /// </summary>
    public sealed class ProjectActivityScanner
    {
        // Tight, honest thresholds so stopped tasks NEVER linger as "Running"
        private const int ExplicitRunningMaxAgeSeconds = 90;  // Protects against zombie status=2 if Antigravity crashed
        private const int DoneStepGraceSeconds = 6;           // Brief anti-flicker window between consecutive tool calls
        private const int FallbackRunningRecencySeconds = 10; // When no explicit step status column exists
        private const int HotDbBypassWindowSeconds = 120;     // Always probe top hot DBs directly on NTFS WAL
        private const int RecentWindowMinutes = 10;
        private const int MaxInspectedConversations = 8;
        private const int MaxHotDbProbes = 6;
        private const int TranscriptTailBytes = 256 * 1024;
        private const int TranscriptHeaderBytes = 64 * 1024;
        private const int TranscriptHeaderHashBytes = 4096;
        private const int BrainSignatureSampleBytes = 512;

        private static readonly Regex CheckboxRegex = new Regex(
            @"^\s*[-*+]\s*\[([ xX/])\]\s+(.+)$",
            RegexOptions.Compiled);
        private static readonly Regex FileUriRegex = new Regex(
            @"file:///[^\x00-\x1F""'<>\]\)\s]{2,260}",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex SenderUuidRegex = new Regex(
            @"\bsender=([0-9a-fA-F][0-9a-fA-F-]{7,63})\b",
            RegexOptions.Compiled);
        private static readonly Regex WorkspaceUriFieldRegex = new Regex(
            "\"workspace(?:_?uris?)\"\\s*:\\s*(?:\\[\\s*)?\"([^\"]+)\"",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private readonly string _homeDir;
        private readonly string _appDataDir;
        private readonly object _cacheLock = new object();

        // Cache for IDE state.vscdb summaries (metadata only)
        private long _vscdbSize;
        private DateTime _vscdbMtimeUtc;
        private Dictionary<string, SummaryMeta> _vscdbSummaries = new Dictionary<string, SummaryMeta>(StringComparer.OrdinalIgnoreCase);

        // Cache for per-conversation quick step probe
        private readonly Dictionary<string, DbQuickCache> _dbQuickCache = new Dictionary<string, DbQuickCache>(StringComparer.OrdinalIgnoreCase);

        // Cache for brain folder parsing (task.md + transcript.jsonl)
        private readonly Dictionary<string, BrainCache> _brainCache = new Dictionary<string, BrainCache>(StringComparer.OrdinalIgnoreCase);

        // Cache for transcript.jsonl header metadata (workspaceUris, sender=<parentUuid>, initial model)
        // so large sessions (> 256 KB) never lose initial metadata once it scrolls out of the tail buffer.
        private readonly Dictionary<string, TranscriptHeaderCache> _transcriptHeaderCache = new Dictionary<string, TranscriptHeaderCache>(StringComparer.OrdinalIgnoreCase);

        // Observed live-change tracker: records exact UTC instant when steps/WAL/brain bytes changed
        private readonly Dictionary<string, SessionChangeTrack> _changeTrack = new Dictionary<string, SessionChangeTrack>(StringComparer.OrdinalIgnoreCase);

        internal enum DbStepRunState
        {
            Unknown = 0,
            Running = 1,
            Waiting = 2,
            Done = 3,
        }

        internal sealed class SummaryMeta
        {
            public string Title = "";
            public string ProjectName = "";
            public string CurrentAction = "";
            public bool IsActive;
            public int TurnCount;
            public DateTime UpdatedUtc;
        }

        private sealed class SessionChangeTrack
        {
            public long LastDbSize;
            public long LastWalSize;
            public ulong LastWalSig;
            public int LastStepCount;
            public long LastTaskSize;
            public ulong LastTaskSig;
            public long LastTranscriptSize;
            public ulong LastTranscriptSig;
            public DateTime LastObservedChangeUtc;
            public bool WasRunning;
        }

        private sealed class DbQuickCache
        {
            public long DbSize;
            public DateTime DbMtimeUtc;
            public long WalSize;
            public DateTime WalMtimeUtc;
            public ulong WalSig;
            public int StepCount;
            public string ProjectName = "";
            public string TaskTitle = "";
            public string CurrentAction = "";
            public int CompletedSteps;
            public int TotalSteps;
            public bool HasInProgressStep;
            public DbStepRunState LatestStepState = DbStepRunState.Unknown;
            public bool LatestStepIsTerminal;
            public bool LatestStepHasToolCall;
        }

        private sealed class TranscriptHeaderCache
        {
            public long CachedPrefixBytes;
            public ulong CachedPrefixHash;
            public string WorkspaceName = "";
            public string ParentSessionId = "";
            public string InitialModelRaw = "";
        }

        private sealed class BrainCache
        {
            public long TaskSize;
            public DateTime TaskMtimeUtc;
            public ulong TaskSig;
            public long TranscriptSize;
            public DateTime TranscriptMtimeUtc;
            public ulong TranscriptSig;
            public string WorkspaceName = "";
            public string ParentSessionId = "";
            public string ModelRaw = "";
            public string TaskTitle = "";
            public string CurrentAction = "";
            public int CompletedSteps;
            public int TotalSteps;
            public bool HasInProgressStep;
            public bool AllStepsDone;
            public bool TurnEnded;
            public bool WaitingForUser;
            public bool HasPendingToolCall;
            public bool LatestStepIsIntermediate;
        }

        public ProjectActivityScanner()
            : this(null, null)
        {
        }

        public ProjectActivityScanner(string homeDirOverride, string appDataDirOverride = null)
        {
            _homeDir = homeDirOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            _appDataDir = appDataDirOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        }

        public ActivityReport Scan(
            DateTime nowUtc,
            IEnumerable<string> extraRoots,
            Dictionary<string, TokenScanner.SessionQuickStats> sessionStats)
        {
            DateTime now = WeekWindow.EnsureUtc(nowUtc);
            var report = new ActivityReport { ScannedUtc = now };

            try
            {
                var dbs = HistoryLocator.FindDatabases(_homeDir, extraRoots);
                var summaries = LoadIdeSummaries();

                // Collect candidate sessions from local conversation DBs sorted by most recent write (.db or -wal)
                var candidates = new List<CandidateDb>(dbs.Count);
                DateTime cutoff24h = now.AddHours(-24);

                for (int i = 0; i < dbs.Count; i++)
                {
                    var db = dbs[i];
                    long dbSize, walSize;
                    DateTime dbMtime, walMtime;
                    ulong walSig;
                    if (!TryStat(db.Path, out dbSize, out dbMtime, out walSize, out walMtime, out walSig))
                        continue;

                    DateTime latestWrite = walMtime > dbMtime ? walMtime : dbMtime;
                    if (latestWrite < cutoff24h)
                        continue;

                    candidates.Add(new CandidateDb
                    {
                        Db = db,
                        DbSize = dbSize,
                        DbMtimeUtc = dbMtime,
                        WalSize = walSize,
                        WalMtimeUtc = walMtime,
                        WalSig = walSig,
                        LatestWriteUtc = latestWrite,
                    });
                }

                candidates.Sort((a, b) => b.LatestWriteUtc.CompareTo(a.LatestWriteUtc));

                int limit = Math.Min(candidates.Count, MaxInspectedConversations);
                var brainIndex = DiscoverBrainDirectories(_homeDir);
                var seenSessions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int hotProbesUsed = 0;

                for (int i = 0; i < limit; i++)
                {
                    var c = candidates[i];
                    if (string.IsNullOrEmpty(c.Db.SessionId) || !seenSessions.Add(c.Db.SessionId))
                        continue;

                    bool isHot = hotProbesUsed < MaxHotDbProbes &&
                                 ((now - c.LatestWriteUtc).TotalSeconds <= HotDbBypassWindowSeconds || WasSessionRunning(c.Db.SessionId));
                    if (isHot) hotProbesUsed++;

                    var proj = BuildProjectActivity(c, isHot, summaries, brainIndex, sessionStats, now);
                    if (proj != null)
                        report.Projects.Add(proj);
                }

                // Also check brain-only active/recent sessions (e.g. fresh task.md / transcript before DB flush)
                foreach (var kv in brainIndex)
                {
                    if (seenSessions.Contains(kv.Key))
                        continue;
                    var brain = ParseBrainDir(kv.Key, kv.Value);
                    DateTime latestBrain = brain.TranscriptMtimeUtc > brain.TaskMtimeUtc ? brain.TranscriptMtimeUtc : brain.TaskMtimeUtc;
                    if (latestBrain == DateTime.MinValue || (now - latestBrain).TotalMinutes > RecentWindowMinutes)
                        continue;

                    SummaryMeta meta;
                    summaries.TryGetValue(kv.Key, out meta);
                    DateTime effectiveWrite = UpdateChangeTrack(kv.Key, 0, 0, 0, 0, brain.TaskSize, brain.TaskSig, brain.TranscriptSize, brain.TranscriptSig, latestBrain, now);
                    double ageSec = Math.Max(0, (now - effectiveWrite).TotalSeconds);

                    var status = ClassifyStatus(
                        quick: null,
                        brain: brain,
                        completed: brain.CompletedSteps,
                        total: brain.TotalSteps,
                        hasInProgress: brain.HasInProgressStep,
                        ageSec: ageSec);

                    SetSessionWasRunning(kv.Key, status == ProjectActivityStatus.Running);

                    string projName = FirstNonEmpty(
                        meta != null ? meta.ProjectName : "",
                        brain.WorkspaceName,
                        "Proyecto local");

                    string action = ResolveActionText(status, brain, null, meta, brain.CompletedSteps, brain.TotalSteps);
                    string brainModelDisplay = !string.IsNullOrEmpty(brain.ModelRaw)
                        ? ModelNames.Display(ModelNames.Normalize(brain.ModelRaw, null))
                        : "";

                    report.Projects.Add(new ProjectActivity
                    {
                        SessionId = kv.Key,
                        ProjectName = Truncate(projName, 44),
                        TaskTitle = Truncate(FirstNonEmpty(brain.TaskTitle, meta != null ? meta.Title : "", ShortId(kv.Key)), 72),
                        CurrentAction = Truncate(action, 88),
                        Client = "App",
                        ModelDisplay = brainModelDisplay,
                        Status = status,
                        CompletedSteps = brain.CompletedSteps,
                        TotalSteps = brain.TotalSteps,
                        LastActivityUtc = effectiveWrite,
                    });
                }

                // Sort: Running first, then Waiting, then Completed/Recent by most recent timestamp
                report.Projects.Sort((a, b) =>
                {
                    int ra = a.IsRunning ? 2 : (a.Status == ProjectActivityStatus.Waiting ? 1 : 0);
                    int rb = b.IsRunning ? 2 : (b.Status == ProjectActivityStatus.Waiting ? 1 : 0);
                    int sc = rb.CompareTo(ra);
                    if (sc != 0) return sc;
                    return b.LastActivityUtc.CompareTo(a.LastActivityUtc);
                });

                int running = 0;
                for (int i = 0; i < report.Projects.Count; i++)
                {
                    if (report.Projects[i].IsRunning) running++;
                }
                report.RunningCount = running;
            }
            catch
            {
                // Activity monitor must never crash the overlay.
            }

            return report;
        }

        private sealed class CandidateDb
        {
            public HistoryDb Db;
            public long DbSize;
            public DateTime DbMtimeUtc;
            public long WalSize;
            public DateTime WalMtimeUtc;
            public ulong WalSig;
            public DateTime LatestWriteUtc;
        }

        private ProjectActivity BuildProjectActivity(
            CandidateDb c,
            bool forceFreshDbProbe,
            Dictionary<string, SummaryMeta> summaries,
            Dictionary<string, string> brainIndex,
            Dictionary<string, TokenScanner.SessionQuickStats> sessionStats,
            DateTime nowUtc)
        {
            string sid = c.Db.SessionId;
            SummaryMeta meta;
            summaries.TryGetValue(sid, out meta);

            DbQuickCache quick = ReadDbQuickCached(c, forceFreshDbProbe);

            BrainCache brain = null;
            string brainDir;
            if (brainIndex.TryGetValue(sid, out brainDir))
            {
                brain = ParseBrainDir(sid, brainDir);
            }

            // ONLY use actual conversation DB/WAL and brain file write times (NEVER state.vscdb tab focus UpdatedUtc!)
            DateTime lastAct = c.LatestWriteUtc;
            if (brain != null)
            {
                if (brain.TaskMtimeUtc > lastAct) lastAct = brain.TaskMtimeUtc;
                if (brain.TranscriptMtimeUtc > lastAct) lastAct = brain.TranscriptMtimeUtc;
            }

            DateTime effectiveWrite = UpdateChangeTrack(
                sid,
                c.DbSize,
                c.WalSize,
                c.WalSig,
                quick.StepCount,
                brain != null ? brain.TaskSize : 0,
                brain != null ? brain.TaskSig : 0UL,
                brain != null ? brain.TranscriptSize : 0,
                brain != null ? brain.TranscriptSig : 0UL,
                lastAct,
                nowUtc);

            double ageSec = Math.Max(0, (nowUtc - effectiveWrite).TotalSeconds);

            int completed = 0;
            int total = 0;
            bool hasInProgress = false;

            if (brain != null && brain.TotalSteps > 0)
            {
                completed = brain.CompletedSteps;
                total = brain.TotalSteps;
                hasInProgress = brain.HasInProgressStep;
            }
            else if (quick.TotalSteps > 0)
            {
                completed = quick.CompletedSteps;
                total = quick.TotalSteps;
                hasInProgress = quick.HasInProgressStep;
            }

            ProjectActivityStatus status = ClassifyStatus(quick, brain, completed, total, hasInProgress, ageSec);
            SetSessionWasRunning(sid, status == ProjectActivityStatus.Running);

            string projectName = FirstNonEmpty(
                meta != null ? meta.ProjectName : "",
                quick.ProjectName,
                brain != null ? brain.WorkspaceName : "",
                "Antigravity " + (string.IsNullOrEmpty(c.Db.Client) ? "Local" : c.Db.Client));

            string taskTitle = FirstNonEmpty(
                meta != null ? meta.Title : "",
                brain != null ? brain.TaskTitle : "",
                quick.TaskTitle,
                "Sesión " + ShortId(sid));

            string currentAction = ResolveActionText(status, brain, quick, meta, completed, total);

            long sessTokens = 0;
            string modelDisplay = "";
            TokenScanner.SessionQuickStats st;
            if (sessionStats != null && sessionStats.TryGetValue(sid, out st))
            {
                sessTokens = st.TotalTokens;
                if (!string.IsNullOrEmpty(st.LatestModel))
                    modelDisplay = ModelNames.Display(st.LatestModel);
            }
            if (string.IsNullOrEmpty(modelDisplay) && brain != null && !string.IsNullOrEmpty(brain.ModelRaw))
            {
                modelDisplay = ModelNames.Display(ModelNames.Normalize(brain.ModelRaw, null));
            }

            int stepCount = Math.Max(quick.StepCount, meta != null ? meta.TurnCount : 0);

            return new ProjectActivity
            {
                SessionId = sid,
                ProjectName = Truncate(projectName, 44),
                TaskTitle = Truncate(taskTitle, 72),
                CurrentAction = Truncate(currentAction, 88),
                Client = c.Db.Client ?? "",
                ModelDisplay = modelDisplay,
                Status = status,
                CompletedSteps = completed,
                TotalSteps = total,
                StepCount = stepCount,
                SessionTokens = sessTokens,
                LastActivityUtc = effectiveWrite,
            };
        }

        private static ProjectActivityStatus ClassifyStatus(
            DbQuickCache quick,
            BrainCache brain,
            int completed,
            int total,
            bool hasInProgress,
            double ageSec)
        {
            DbStepRunState dbState = quick != null ? quick.LatestStepState : DbStepRunState.Unknown;
            bool dbTerminal = quick != null && quick.LatestStepIsTerminal;
            bool allChecklistDone = (total > 0 && completed >= total && !hasInProgress)
                                    || (brain != null && brain.AllStepsDone);
            bool transcriptTurnEnded = brain != null && brain.TurnEnded;
            bool transcriptWaiting = brain != null && brain.WaitingForUser;
            bool hasPendingToolCall = brain != null && brain.HasPendingToolCall && !transcriptTurnEnded;
            bool latestTranscriptIntermediate = brain != null
                                                && (brain.HasPendingToolCall || brain.LatestStepIsIntermediate)
                                                && !transcriptTurnEnded;
            bool checklistSuppressedByNewerTurn = hasPendingToolCall
                                                  || (latestTranscriptIntermediate
                                                      && brain != null
                                                      && brain.TaskSize > 0
                                                      && brain.TranscriptMtimeUtc > brain.TaskMtimeUtc);

            // 1. Explicit Waiting-for-user state (CORTEX_STEP_STATUS_WAITING = 9 or ask_question) -> immediate Waiting
            if (dbState == DbStepRunState.Waiting || (transcriptWaiting && dbState != DbStepRunState.Running))
            {
                return ageSec <= RecentWindowMinutes * 60
                    ? ProjectActivityStatus.Waiting
                    : ProjectActivityStatus.Idle;
            }

            // 2. Explicit completion signals -> IMMEDIATE Completed (0 s delay, NEVER stuck Running!)
            if (allChecklistDone && dbState != DbStepRunState.Running && !checklistSuppressedByNewerTurn)
            {
                return ageSec <= RecentWindowMinutes * 60
                    ? ProjectActivityStatus.Completed
                    : ProjectActivityStatus.Idle;
            }

            if (dbState == DbStepRunState.Done && dbTerminal && !latestTranscriptIntermediate)
            {
                return ageSec <= RecentWindowMinutes * 60
                    ? ProjectActivityStatus.Completed
                    : ProjectActivityStatus.Idle;
            }

            if (transcriptTurnEnded && dbState != DbStepRunState.Running)
            {
                return ageSec <= RecentWindowMinutes * 60
                    ? ProjectActivityStatus.Completed
                    : ProjectActivityStatus.Idle;
            }

            // 3. Explicit Running step in SQLite DB (CORTEX_STEP_STATUS_GENERATING=1 / RUNNING=2)
            //    or active tool call in newest transcript PLANNER_RESPONSE line.
            if (dbState == DbStepRunState.Running || hasPendingToolCall)
            {
                // Cap at 90s to avoid zombie status if Antigravity crashed or was force-killed mid-step.
                if (ageSec <= ExplicitRunningMaxAgeSeconds)
                    return ProjectActivityStatus.Running;
                return ageSec <= RecentWindowMinutes * 60
                    ? ProjectActivityStatus.Recent
                    : ProjectActivityStatus.Idle;
            }

            // 4. Non-terminal DONE step (e.g. a tool call or tool result just completed; next LLM step usually starts within 1–5s)
            if (dbState == DbStepRunState.Done)
            {
                if (ageSec <= DoneStepGraceSeconds)
                    return ProjectActivityStatus.Running;
                return ageSec <= RecentWindowMinutes * 60
                    ? ProjectActivityStatus.Recent
                    : ProjectActivityStatus.Idle;
            }

            // 5. Fallback when no explicit step status column exists (legacy DB or brain-only session):
            //    tight 10-second active-write window (12s if actively marking a [/] step without turn-end).
            int fallbackLimit = (hasInProgress && !transcriptTurnEnded)
                ? FallbackRunningRecencySeconds + 2
                : FallbackRunningRecencySeconds;

            if (ageSec <= fallbackLimit)
                return ProjectActivityStatus.Running;

            if (ageSec <= RecentWindowMinutes * 60)
                return ProjectActivityStatus.Recent;

            return ProjectActivityStatus.Idle;
        }

        private static string ResolveActionText(
            ProjectActivityStatus status,
            BrainCache brain,
            DbQuickCache quick,
            SummaryMeta meta,
            int completed,
            int total)
        {
            if (status == ProjectActivityStatus.Running)
            {
                return FirstNonEmpty(
                    brain != null ? brain.CurrentAction : "",
                    quick != null ? quick.CurrentAction : "",
                    meta != null ? meta.CurrentAction : "",
                    "Procesando paso…");
            }

            if (status == ProjectActivityStatus.Completed)
            {
                return total > 0 && completed >= total
                    ? "Tarea completada (" + completed + "/" + total + ") · detenido"
                    : "Tarea finalizada · sistema detenido";
            }

            if (status == ProjectActivityStatus.Waiting)
            {
                return "Esperando tu respuesta o aprobación";
            }

            // Recent / Idle: NEVER display stale active gerunds ("Ejecutando...", "Analizando...")
            return "Detenido · sin tareas en ejecución";
        }

        private bool WasSessionRunning(string sessionId)
        {
            lock (_cacheLock)
            {
                SessionChangeTrack tr;
                return _changeTrack.TryGetValue(sessionId, out tr) && tr.WasRunning;
            }
        }

        private void SetSessionWasRunning(string sessionId, bool running)
        {
            lock (_cacheLock)
            {
                SessionChangeTrack tr;
                if (_changeTrack.TryGetValue(sessionId, out tr))
                    tr.WasRunning = running;
            }
        }

        private DateTime UpdateChangeTrack(
            string sessionId,
            long dbSize,
            long walSize,
            ulong walSig,
            int stepCount,
            long taskSize,
            ulong taskSig,
            long transcriptSize,
            ulong transcriptSig,
            DateTime fileMtimeUtc,
            DateTime nowUtc)
        {
            lock (_cacheLock)
            {
                SessionChangeTrack tr;
                if (!_changeTrack.TryGetValue(sessionId, out tr))
                {
                    tr = new SessionChangeTrack
                    {
                        LastDbSize = dbSize,
                        LastWalSize = walSize,
                        LastWalSig = walSig,
                        LastStepCount = stepCount,
                        LastTaskSize = taskSize,
                        LastTaskSig = taskSig,
                        LastTranscriptSize = transcriptSize,
                        LastTranscriptSig = transcriptSig,
                        LastObservedChangeUtc = fileMtimeUtc,
                    };
                    _changeTrack[sessionId] = tr;
                    return fileMtimeUtc;
                }

                bool changed = tr.LastDbSize != dbSize
                            || tr.LastWalSize != walSize
                            || tr.LastWalSig != walSig
                            || tr.LastStepCount != stepCount
                            || tr.LastTaskSize != taskSize
                            || tr.LastTaskSig != taskSig
                            || tr.LastTranscriptSize != transcriptSize
                            || tr.LastTranscriptSig != transcriptSig;

                if (changed)
                {
                    tr.LastDbSize = dbSize;
                    tr.LastWalSize = walSize;
                    tr.LastWalSig = walSig;
                    tr.LastStepCount = stepCount;
                    tr.LastTaskSize = taskSize;
                    tr.LastTaskSig = taskSig;
                    tr.LastTranscriptSize = transcriptSize;
                    tr.LastTranscriptSig = transcriptSig;
                    // On NTFS when fileMtime lags behind an actual byte write, use nowUtc!
                    tr.LastObservedChangeUtc = fileMtimeUtc > nowUtc ? fileMtimeUtc : nowUtc;
                }
                else if (fileMtimeUtc > tr.LastObservedChangeUtc)
                {
                    tr.LastObservedChangeUtc = fileMtimeUtc;
                }

                return tr.LastObservedChangeUtc;
            }
        }

        // =========================================================================
        // 1) Brain directory discovery + task.md / transcript.jsonl parsing
        // =========================================================================

        public static List<string> GetBrainWatchDirectories(string homeDir)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(homeDir)) return result;

            string[] rels =
            {
                Path.Combine(".gemini", "antigravity", "brain"),
                Path.Combine(".gemini", "antigravity-cli", "brain"),
                Path.Combine(".gemini", "antigravity-ide", "brain"),
                Path.Combine(".gemini", "jetski", "brain"),
            };

            for (int i = 0; i < rels.Length; i++)
            {
                try
                {
                    string full = Path.Combine(homeDir, rels[i]);
                    if (Directory.Exists(full))
                        result.Add(full);
                }
                catch { }
            }
            return result;
        }

        private static Dictionary<string, string> DiscoverBrainDirectories(string homeDir)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var roots = GetBrainWatchDirectories(homeDir);
            for (int i = 0; i < roots.Count; i++)
            {
                try
                {
                    string[] subs = Directory.GetDirectories(roots[i]);
                    for (int j = 0; j < subs.Length; j++)
                    {
                        string name = Path.GetFileName(subs[j]);
                        if (!string.IsNullOrEmpty(name) && !map.ContainsKey(name))
                            map[name] = subs[j];
                    }
                }
                catch { }
            }
            return map;
        }

        private BrainCache ParseBrainDir(string sessionId, string brainDir)
        {
            string taskPath = Path.Combine(brainDir, "task.md");
            string transcriptPath = Path.Combine(brainDir, ".system_generated", "logs", "transcript.jsonl");

            long taskSize = 0, trSize = 0;
            DateTime taskMtime = DateTime.MinValue, trMtime = DateTime.MinValue;

            TryStatSingle(taskPath, out taskSize, out taskMtime);
            TryStatSingle(transcriptPath, out trSize, out trMtime);

            ulong taskSig = taskSize > 0 ? ComputeFileEdgeSignature(taskPath, 256) : 0UL;
            ulong trSig = trSize > 0 ? ComputeFileEdgeSignature(transcriptPath, BrainSignatureSampleBytes) : 0UL;

            lock (_cacheLock)
            {
                BrainCache cached;
                if (_brainCache.TryGetValue(sessionId, out cached) &&
                    cached.TaskSize == taskSize && cached.TaskMtimeUtc == taskMtime && cached.TaskSig == taskSig &&
                    cached.TranscriptSize == trSize && cached.TranscriptMtimeUtc == trMtime && cached.TranscriptSig == trSig)
                {
                    return cached;
                }
            }

            var parsed = new BrainCache
            {
                TaskSize = taskSize,
                TaskMtimeUtc = taskMtime,
                TaskSig = taskSig,
                TranscriptSize = trSize,
                TranscriptMtimeUtc = trMtime,
                TranscriptSig = trSig,
            };

            if (taskSize > 0 && taskSize <= 256 * 1024)
            {
                try
                {
                    string text = ReadFileShared(taskPath, 256 * 1024);
                    ParseTaskMarkdown(text, parsed);
                }
                catch { }
            }

            if (trSize > 0)
            {
                try
                {
                    TranscriptHeaderCache header = GetOrReadTranscriptHeader(sessionId, transcriptPath, trSize);
                    string tail = ReadFileTailShared(transcriptPath, TranscriptTailBytes);
                    ParseTranscriptTail(tail, parsed);

                    // Prefer header workspaceUris / sender=<parentUuid> so long sessions (> 256 KB)
                    // never lose initial session metadata after it scrolls past the tail buffer.
                    if (header != null)
                    {
                        if (!string.IsNullOrEmpty(header.WorkspaceName))
                            parsed.WorkspaceName = header.WorkspaceName;
                        if (!string.IsNullOrEmpty(header.ParentSessionId))
                            parsed.ParentSessionId = header.ParentSessionId;
                        if (string.IsNullOrEmpty(parsed.ModelRaw) && !string.IsNullOrEmpty(header.InitialModelRaw))
                            parsed.ModelRaw = header.InitialModelRaw;
                    }
                }
                catch { }
            }

            lock (_cacheLock)
            {
                _brainCache[sessionId] = parsed;
            }
            return parsed;
        }

        private TranscriptHeaderCache GetOrReadTranscriptHeader(string sessionId, string transcriptPath, long fileSize)
        {
            long hashBytes = Math.Min(fileSize, TranscriptHeaderHashBytes);
            ulong prefixHash = ComputeFilePrefixHash(transcriptPath, hashBytes);

            lock (_cacheLock)
            {
                TranscriptHeaderCache cached;
                if (_transcriptHeaderCache.TryGetValue(sessionId, out cached) &&
                    cached.CachedPrefixHash == prefixHash &&
                    fileSize >= cached.CachedPrefixBytes &&
                    (cached.CachedPrefixBytes >= TranscriptHeaderBytes || fileSize == cached.CachedPrefixBytes))
                {
                    return cached;
                }
            }

            var fresh = new TranscriptHeaderCache
            {
                CachedPrefixBytes = Math.Min(fileSize, TranscriptHeaderBytes),
                CachedPrefixHash = prefixHash,
            };

            try
            {
                string headText = ReadFileShared(transcriptPath, TranscriptHeaderBytes);
                ParseTranscriptHeader(headText, fresh);
            }
            catch { }

            lock (_cacheLock)
            {
                _transcriptHeaderCache[sessionId] = fresh;
            }
            return fresh;
        }

        private static void ParseTranscriptHeader(string headerText, TranscriptHeaderCache target)
        {
            if (string.IsNullOrEmpty(headerText))
                return;

            string[] lines = headerText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length < 2 || line[0] != '{')
                    continue;

                if (string.IsNullOrEmpty(target.ParentSessionId))
                {
                    var sm = SenderUuidRegex.Match(line);
                    if (sm.Success)
                        target.ParentSessionId = sm.Groups[1].Value;
                }

                try
                {
                    var obj = Json.Parse(line) as Dictionary<string, object>;
                    if (obj != null)
                    {
                        if (string.IsNullOrEmpty(target.WorkspaceName))
                            target.WorkspaceName = ExtractWorkspaceFromJson(obj) ?? "";
                        if (string.IsNullOrEmpty(target.ParentSessionId))
                            target.ParentSessionId = ExtractSenderFromJson(obj) ?? "";
                        if (string.IsNullOrEmpty(target.InitialModelRaw))
                            target.InitialModelRaw = ExtractModelFromJson(obj) ?? "";
                    }
                }
                catch
                {
                    // Header slice may truncate the last JSON line; salvage workspaceUris if present.
                    if (string.IsNullOrEmpty(target.WorkspaceName))
                    {
                        var wm = WorkspaceUriFieldRegex.Match(line);
                        if (wm.Success)
                        {
                            string name = ProjectNameFromUri(UnescapeJsonBasic(wm.Groups[1].Value));
                            if (!string.IsNullOrEmpty(name))
                                target.WorkspaceName = name;
                        }
                    }
                }

                if (!string.IsNullOrEmpty(target.WorkspaceName) &&
                    !string.IsNullOrEmpty(target.ParentSessionId) &&
                    !string.IsNullOrEmpty(target.InitialModelRaw))
                {
                    break;
                }
            }
        }

        public static void ParseTaskMarkdown(string markdown, out string title, out string currentAction, out int completed, out int total, out bool hasInProgress)
        {
            var bc = new BrainCache();
            ParseTaskMarkdown(markdown, bc);
            title = bc.TaskTitle;
            currentAction = bc.CurrentAction;
            completed = bc.CompletedSteps;
            total = bc.TotalSteps;
            hasInProgress = bc.HasInProgressStep;
        }

        private static void ParseTaskMarkdown(string markdown, BrainCache target)
        {
            if (string.IsNullOrEmpty(markdown)) return;
            string firstPending = "";
            string inProgress = "";
            int done = 0;
            int total = 0;

            using (var sr = new StringReader(markdown))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    string trimmed = line.Trim();
                    if (string.IsNullOrEmpty(trimmed)) continue;

                    if (string.IsNullOrEmpty(target.TaskTitle) && trimmed.StartsWith("#", StringComparison.Ordinal))
                    {
                        target.TaskTitle = trimmed.TrimStart('#', ' ', '\t');
                        continue;
                    }

                    var m = CheckboxRegex.Match(line);
                    if (!m.Success) continue;

                    total++;
                    char mark = m.Groups[1].Value[0];
                    string itemText = m.Groups[2].Value.Trim();
                    if (mark == 'x' || mark == 'X')
                    {
                        done++;
                    }
                    else if (mark == '/')
                    {
                        target.HasInProgressStep = true;
                        inProgress = itemText;
                    }
                    else if (string.IsNullOrEmpty(firstPending))
                    {
                        firstPending = itemText;
                    }
                }
            }

            if (total > 0)
            {
                target.CompletedSteps = done;
                target.TotalSteps = total;
                if (done >= total && !target.HasInProgressStep)
                {
                    target.AllStepsDone = true;
                    target.CurrentAction = "Tarea completada (" + done + "/" + total + ")";
                }
                else if (!string.IsNullOrEmpty(inProgress))
                {
                    target.CurrentAction = inProgress;
                }
                else if (done < total && !string.IsNullOrEmpty(firstPending))
                {
                    target.CurrentAction = firstPending;
                }
            }
        }

        public static void ParseTranscriptTail(string tail, out string focus, out int completed, out int total, out bool hasInProgress)
        {
            var bc = new BrainCache();
            ParseTranscriptTail(tail, bc);
            focus = bc.CurrentAction;
            completed = bc.CompletedSteps;
            total = bc.TotalSteps;
            hasInProgress = bc.HasInProgressStep;
        }

        public static void ParseTranscriptTail(string tail, out string focus, out int completed, out int total, out bool hasInProgress, out bool turnEnded, out bool waitingForUser)
        {
            string ws, model;
            ParseTranscriptTail(tail, out focus, out completed, out total, out hasInProgress, out turnEnded, out waitingForUser, out ws, out model);
        }

        public static void ParseTranscriptTail(
            string tail,
            out string focus,
            out int completed,
            out int total,
            out bool hasInProgress,
            out bool turnEnded,
            out bool waitingForUser,
            out string workspaceName,
            out string modelRaw)
        {
            var bc = new BrainCache();
            ParseTranscriptTail(tail, bc);
            focus = bc.CurrentAction;
            completed = bc.CompletedSteps;
            total = bc.TotalSteps;
            hasInProgress = bc.HasInProgressStep;
            turnEnded = bc.TurnEnded;
            waitingForUser = bc.WaitingForUser;
            workspaceName = bc.WorkspaceName;
            modelRaw = bc.ModelRaw;
        }

        private static void ParseTranscriptTail(string tail, BrainCache target)
        {
            if (string.IsNullOrEmpty(tail)) return;
            string[] lines = tail.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

            string latestFocus = "";
            string latestStepTitle = "";
            string latestToolAction = "";
            string newestToolCallAction = "";
            int stepsDone = 0;
            int stepsTotal = 0;
            bool stepsInProgress = false;
            bool inspectedNewestJson = false;

            // Scan from newest line backward
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                string line = lines[i].Trim();
                if (line.Length < 2 || line[0] != '{') continue;

                // Always inspect the VERY LAST valid JSON line to know if the agent turn has finished or is waiting!
                if (!inspectedNewestJson)
                {
                    inspectedNewestJson = true;
                    try
                    {
                        var lastObj = Json.Parse(line) as Dictionary<string, object>;
                        if (lastObj != null)
                        {
                            string newestToolName;
                            DetectTranscriptTerminalState(lastObj, line, target, out newestToolName);
                            if (!string.IsNullOrEmpty(newestToolName))
                                newestToolCallAction = FriendlyToolAction(newestToolName);
                            TryExtractWorkspaceFromJson(lastObj, target);
                            if (string.IsNullOrEmpty(target.ModelRaw))
                                target.ModelRaw = ExtractModelFromJson(lastObj) ?? "";
                            if (string.IsNullOrEmpty(target.ParentSessionId))
                                target.ParentSessionId = ExtractSenderFromJson(lastObj) ?? "";
                        }
                    }
                    catch { }
                }

                // Quick string filter before full JSON parse (keeps parsing super fast)
                bool hasSteps = line.IndexOf("update_steps", StringComparison.OrdinalIgnoreCase) >= 0;
                bool hasFocus = line.IndexOf("update_focus", StringComparison.OrdinalIgnoreCase) >= 0;
                bool hasToolAction = line.IndexOf("toolAction", StringComparison.OrdinalIgnoreCase) >= 0
                                     || line.IndexOf("task_boundary", StringComparison.OrdinalIgnoreCase) >= 0;
                bool hasWorkspace = string.IsNullOrEmpty(target.WorkspaceName) &&
                                    (line.IndexOf("\"cwd\"", StringComparison.OrdinalIgnoreCase) >= 0
                                     || line.IndexOf("\"workspace", StringComparison.OrdinalIgnoreCase) >= 0
                                     || line.IndexOf("file:///", StringComparison.OrdinalIgnoreCase) >= 0);
                bool hasModel = string.IsNullOrEmpty(target.ModelRaw) &&
                                line.IndexOf("\"model\"", StringComparison.OrdinalIgnoreCase) >= 0;
                bool hasSender = string.IsNullOrEmpty(target.ParentSessionId) &&
                                 line.IndexOf("sender=", StringComparison.OrdinalIgnoreCase) >= 0;

                if (!hasSteps && !hasFocus && !hasToolAction && !hasWorkspace && !hasModel && !hasSender)
                    continue;

                try
                {
                    var obj = Json.Parse(line) as Dictionary<string, object>;
                    if (obj == null) continue;

                    if (hasWorkspace)
                        TryExtractWorkspaceFromJson(obj, target);
                    if (hasModel)
                        target.ModelRaw = ExtractModelFromJson(obj) ?? "";
                    if (hasSender)
                        target.ParentSessionId = ExtractSenderFromJson(obj) ?? "";

                    if (stepsTotal == 0 && hasSteps)
                    {
                        ExtractStepsFromJsonTree(obj, out stepsDone, out stepsTotal, out latestStepTitle, out stepsInProgress);
                    }
                    if (string.IsNullOrEmpty(latestFocus) && hasFocus)
                    {
                        string rawFocus = FindStringByKey(obj, "focus", 0) ?? "";
                        latestFocus = UnquoteJsonArgString(rawFocus);
                    }
                    if (string.IsNullOrEmpty(latestToolAction) && hasToolAction)
                    {
                        string rawAction = FindStringByKey(obj, "TaskStatus", 0)
                                           ?? FindStringByKey(obj, "toolAction", 0)
                                           ?? "";
                        latestToolAction = UnquoteJsonArgString(rawAction);
                    }
                }
                catch { }

                if (stepsTotal > 0 &&
                    !string.IsNullOrEmpty(latestFocus) &&
                    !string.IsNullOrEmpty(target.WorkspaceName) &&
                    !string.IsNullOrEmpty(target.ModelRaw))
                {
                    break;
                }
            }

            if (stepsTotal > 0)
            {
                target.CompletedSteps = stepsDone;
                target.TotalSteps = stepsTotal;
                target.HasInProgressStep = stepsInProgress;
                if (stepsDone >= stepsTotal && !stepsInProgress)
                    target.AllStepsDone = true;
            }

            string bestAction = FirstNonEmpty(latestFocus, latestStepTitle, latestToolAction, newestToolCallAction);
            if (!string.IsNullOrEmpty(bestAction))
                target.CurrentAction = bestAction;
        }

        private static void DetectTranscriptTerminalState(
            Dictionary<string, object> obj,
            string rawLine,
            BrainCache target,
            out string newestToolName)
        {
            newestToolName = "";
            string type = (GetTopString(obj, "type") ?? "").ToLowerInvariant();
            string role = (GetTopString(obj, "role") ?? "").ToLowerInvariant();
            string source = (GetTopString(obj, "source") ?? "").ToLowerInvariant();
            string tool = (GetTopString(obj, "tool") ?? GetTopString(obj, "tool_name") ?? GetTopString(obj, "name") ?? "").ToLowerInvariant();
            string status = (GetTopString(obj, "status") ?? GetTopString(obj, "state") ?? "").ToLowerInvariant();
            string finishReason = (GetTopString(obj, "finishReason") ?? GetTopString(obj, "finish_reason") ?? "").ToLowerInvariant();

            bool hasPendingToolCall, hasAskQuestion, hasNotifyUser;
            InspectToolCallsInJson(obj, out hasPendingToolCall, out hasAskQuestion, out hasNotifyUser, out newestToolName);

            // 1. Explicit waiting-for-user signals (highest priority)
            if (tool == "ask_question" || hasAskQuestion ||
                status == "waiting" || status == "waiting_for_input" || status == "waiting_for_user")
            {
                target.WaitingForUser = true;
                target.TurnEnded = true;
                target.HasPendingToolCall = false;
                target.LatestStepIsIntermediate = false;
                return;
            }

            // 2. Actively generating / running step
            if (status == "generating" || status == "running" || status == "in_progress" || status == "pending")
            {
                target.TurnEnded = false;
                target.LatestStepIsIntermediate = true;
                target.HasPendingToolCall = hasPendingToolCall;
                return;
            }

            // 3. Pending non-terminal tool_calls / functionCall inside PLANNER_RESPONSE (even with step status:"DONE")
            if (hasPendingToolCall)
            {
                target.TurnEnded = false;
                target.LatestStepIsIntermediate = true;
                target.HasPendingToolCall = true;
                return;
            }

            // 4. Intermediate step types in real transcript.jsonl (SYSTEM_MESSAGE, USER_INPUT, GENERIC tool result):
            //    their step-level "status":"DONE" (or "ERROR" on a single tool call) does NOT mean the turn ended!
            bool isIntermediateType = type == "system_message"
                                      || type == "user_input"
                                      || type == "generic"
                                      || type == "tool"
                                      || type == "tool_result"
                                      || type == "tool_response"
                                      || type == "function_response"
                                      || (string.IsNullOrEmpty(type) && (role == "user" || role == "system" || role == "tool" || source == "user" || source == "system"));
            if (isIntermediateType)
            {
                target.TurnEnded = false;
                target.LatestStepIsIntermediate = true;
                target.HasPendingToolCall = false;
                return;
            }

            // 5. Explicit turn-finished / idle signals
            if (tool == "notify_user" || hasNotifyUser)
            {
                target.TurnEnded = true;
                target.HasPendingToolCall = false;
                target.LatestStepIsIntermediate = false;
                return;
            }

            if (type == "turn_complete" || type == "final_response" || type == "assistant_final" || type == "idle" || type == "done"
                || status == "idle" || status == "done" || status == "completed" || status == "finished" || status == "canceled" || status == "cancelled" || status == "error")
            {
                // Make sure an update_steps line whose nested step has status:"done" is NOT misclassified if another step is in_progress
                if (tool != "update_steps" && rawLine.IndexOf("\"in_progress\"", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    target.TurnEnded = true;
                    target.HasPendingToolCall = false;
                    target.LatestStepIsIntermediate = false;
                    return;
                }
                target.TurnEnded = false;
                target.LatestStepIsIntermediate = true;
                return;
            }

            // 6. Assistant / model / PLANNER_RESPONSE final reply without pending tool calls
            bool isAssistant = role == "assistant" || role == "model" || type == "planner_response";
            if (isAssistant || finishReason == "stop")
            {
                target.TurnEnded = true;
                target.HasPendingToolCall = false;
                target.LatestStepIsIntermediate = false;
            }
        }

        private static void InspectToolCallsInJson(
            Dictionary<string, object> obj,
            out bool hasPendingToolCall,
            out bool hasAskQuestion,
            out bool hasNotifyUser,
            out string newestToolName)
        {
            hasPendingToolCall = false;
            hasAskQuestion = false;
            hasNotifyUser = false;
            newestToolName = "";

            if (obj == null)
                return;

            string[] arrayOrObjKeys = { "tool_calls", "toolCalls", "functionCall", "function_call", "tool_use" };
            for (int k = 0; k < arrayOrObjKeys.Length; k++)
            {
                object val;
                if (!obj.TryGetValue(arrayOrObjKeys[k], out val) || val == null)
                    continue;
                InspectToolCallNode(val, ref hasPendingToolCall, ref hasAskQuestion, ref hasNotifyUser, ref newestToolName);
            }

            // Gemini-style nested content.parts[].functionCall
            object contentObj;
            if (obj.TryGetValue("content", out contentObj) && contentObj is Dictionary<string, object>)
                InspectPartsForToolCalls((Dictionary<string, object>)contentObj, ref hasPendingToolCall, ref hasAskQuestion, ref hasNotifyUser, ref newestToolName);
            object messageObj;
            if (obj.TryGetValue("message", out messageObj) && messageObj is Dictionary<string, object>)
                InspectPartsForToolCalls((Dictionary<string, object>)messageObj, ref hasPendingToolCall, ref hasAskQuestion, ref hasNotifyUser, ref newestToolName);
            InspectPartsForToolCalls(obj, ref hasPendingToolCall, ref hasAskQuestion, ref hasNotifyUser, ref newestToolName);
        }

        private static void InspectPartsForToolCalls(
            Dictionary<string, object> container,
            ref bool hasPendingToolCall,
            ref bool hasAskQuestion,
            ref bool hasNotifyUser,
            ref string newestToolName)
        {
            object partsObj;
            if (!container.TryGetValue("parts", out partsObj) || !(partsObj is List<object>))
                return;
            var parts = (List<object>)partsObj;
            for (int i = 0; i < parts.Count; i++)
            {
                var part = parts[i] as Dictionary<string, object>;
                if (part == null) continue;
                object fc;
                if (part.TryGetValue("functionCall", out fc) && fc != null)
                    InspectToolCallNode(fc, ref hasPendingToolCall, ref hasAskQuestion, ref hasNotifyUser, ref newestToolName);
                else if (part.TryGetValue("function_call", out fc) && fc != null)
                    InspectToolCallNode(fc, ref hasPendingToolCall, ref hasAskQuestion, ref hasNotifyUser, ref newestToolName);
                else if (part.TryGetValue("tool_use", out fc) && fc != null)
                    InspectToolCallNode(fc, ref hasPendingToolCall, ref hasAskQuestion, ref hasNotifyUser, ref newestToolName);
            }
        }

        private static void InspectToolCallNode(
            object node,
            ref bool hasPendingToolCall,
            ref bool hasAskQuestion,
            ref bool hasNotifyUser,
            ref string newestToolName)
        {
            var list = node as List<object>;
            if (list != null)
            {
                for (int i = 0; i < list.Count; i++)
                    InspectToolCallNode(list[i], ref hasPendingToolCall, ref hasAskQuestion, ref hasNotifyUser, ref newestToolName);
                return;
            }

            var dict = node as Dictionary<string, object>;
            if (dict == null)
                return;

            string rawName = GetTopString(dict, "name")
                             ?? GetTopString(dict, "tool_name")
                             ?? GetTopString(dict, "tool");
            if (string.IsNullOrEmpty(rawName))
            {
                object fnObj;
                if (dict.TryGetValue("function", out fnObj) && fnObj is Dictionary<string, object>)
                    rawName = GetTopString((Dictionary<string, object>)fnObj, "name");
            }

            string name = (UnquoteJsonArgString(rawName) ?? "").Trim();
            string lower = name.ToLowerInvariant();
            if (lower == "ask_question")
            {
                hasAskQuestion = true;
                if (string.IsNullOrEmpty(newestToolName)) newestToolName = name;
            }
            else if (lower == "notify_user")
            {
                hasNotifyUser = true;
                if (string.IsNullOrEmpty(newestToolName)) newestToolName = name;
            }
            else
            {
                hasPendingToolCall = true;
                if (!string.IsNullOrEmpty(name) && string.IsNullOrEmpty(newestToolName))
                    newestToolName = name;
            }
        }

        private static void TryExtractWorkspaceFromJson(Dictionary<string, object> obj, BrainCache target)
        {
            if (!string.IsNullOrEmpty(target.WorkspaceName)) return;
            string name = ExtractWorkspaceFromJson(obj);
            if (!string.IsNullOrEmpty(name))
                target.WorkspaceName = name;
        }

        private static string ExtractWorkspaceFromJson(Dictionary<string, object> obj)
        {
            if (obj == null) return null;
            string raw = FindFirstStringOrListItemByKey(obj, "workspaceUris", 0)
                         ?? FindFirstStringOrListItemByKey(obj, "workspace_uris", 0)
                         ?? FindFirstStringOrListItemByKey(obj, "workspaceUri", 0)
                         ?? FindFirstStringOrListItemByKey(obj, "workspace_uri", 0)
                         ?? FindFirstStringOrListItemByKey(obj, "workspace", 0)
                         ?? FindFirstStringOrListItemByKey(obj, "cwd", 0)
                         ?? FindFirstStringOrListItemByKey(obj, "Cwd", 0);
            if (string.IsNullOrEmpty(raw))
                return null;
            string unquoted = UnquoteJsonArgString(raw);
            string name = ProjectNameFromUri(unquoted);
            return string.IsNullOrEmpty(name) ? null : name;
        }

        private static string ExtractModelFromJson(Dictionary<string, object> obj)
        {
            if (obj == null) return null;
            string model = GetTopString(obj, "model");
            return string.IsNullOrWhiteSpace(model) ? null : model.Trim();
        }

        private static string ExtractSenderFromJson(Dictionary<string, object> obj)
        {
            if (obj == null) return null;
            string direct = GetTopString(obj, "parentSessionId")
                            ?? GetTopString(obj, "parent_session_id")
                            ?? GetTopString(obj, "parentConversationId")
                            ?? GetTopString(obj, "sender");
            if (!string.IsNullOrWhiteSpace(direct))
                return direct.Trim();

            string content = GetTopString(obj, "content");
            if (!string.IsNullOrEmpty(content))
            {
                var m = SenderUuidRegex.Match(content);
                if (m.Success)
                    return m.Groups[1].Value;
            }
            return null;
        }

        private static string GetTopString(Dictionary<string, object> obj, string key)
        {
            if (obj == null) return null;
            object v;
            if (obj.TryGetValue(key, out v) && v is string && !string.IsNullOrWhiteSpace((string)v))
                return ((string)v).Trim();
            return null;
        }

        private static string FindFirstStringOrListItemByKey(object node, string targetKey, int depth)
        {
            if (depth > 6 || node == null) return null;
            var dict = node as Dictionary<string, object>;
            if (dict != null)
            {
                object v;
                if (dict.TryGetValue(targetKey, out v) && v != null)
                {
                    if (v is string && !string.IsNullOrWhiteSpace((string)v))
                        return ((string)v).Trim();
                    var arr = v as List<object>;
                    if (arr != null)
                    {
                        for (int i = 0; i < arr.Count; i++)
                        {
                            var s = arr[i] as string;
                            if (!string.IsNullOrWhiteSpace(s))
                                return s.Trim();
                        }
                    }
                }
                foreach (var val in dict.Values)
                {
                    if (val is Dictionary<string, object> || val is List<object>)
                    {
                        string found = FindFirstStringOrListItemByKey(val, targetKey, depth + 1);
                        if (!string.IsNullOrEmpty(found)) return found;
                    }
                }
            }
            else if (node is List<object>)
            {
                var list = (List<object>)node;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    string found = FindFirstStringOrListItemByKey(list[i], targetKey, depth + 1);
                    if (!string.IsNullOrEmpty(found)) return found;
                }
            }
            return null;
        }

        private static string UnquoteJsonArgString(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            string t = s.Trim();
            if (t.Length >= 2 && t[0] == '"' && t[t.Length - 1] == '"')
            {
                try
                {
                    var parsed = Json.Parse(t) as string;
                    if (parsed != null)
                        return parsed.Trim();
                }
                catch { }
                return t.Substring(1, t.Length - 2).Trim();
            }
            return t;
        }

        private static string UnescapeJsonBasic(string s)
        {
            if (string.IsNullOrEmpty(s) || s.IndexOf('\\') < 0)
                return s;
            try
            {
                var parsed = Json.Parse("\"" + s + "\"") as string;
                if (parsed != null)
                    return parsed;
            }
            catch { }
            return s.Replace("\\\\", "\\").Replace("\\/", "/");
        }

        private static bool ExtractStepsFromJsonTree(object node, out int done, out int total, out string activeTitle, out bool hasInProgress)
        {
            done = 0;
            total = 0;
            activeTitle = "";
            hasInProgress = false;

            var dict = node as Dictionary<string, object>;
            if (dict != null)
            {
                object stepsObj;
                if (dict.TryGetValue("steps", out stepsObj) && stepsObj is List<object>)
                {
                    var list = (List<object>)stepsObj;
                    int d = 0, t = 0;
                    string act = "";
                    bool inProg = false;
                    for (int i = 0; i < list.Count; i++)
                    {
                        var item = list[i] as Dictionary<string, object>;
                        if (item == null) continue;
                        object titleObj, statusObj;
                        item.TryGetValue("title", out titleObj);
                        item.TryGetValue("status", out statusObj);
                        string title = titleObj as string ?? "";
                        string st = statusObj as string ?? "";
                        if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(st)) continue;
                        t++;
                        if (string.Equals(st, "done", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(st, "completed", StringComparison.OrdinalIgnoreCase))
                        {
                            d++;
                        }
                        else if (string.Equals(st, "in_progress", StringComparison.OrdinalIgnoreCase))
                        {
                            inProg = true;
                            if (string.IsNullOrEmpty(act)) act = title;
                        }
                    }
                    if (t > 0)
                    {
                        done = d;
                        total = t;
                        activeTitle = act;
                        hasInProgress = inProg;
                        return true;
                    }
                }

                foreach (var val in dict.Values)
                {
                    if (val is Dictionary<string, object> || val is List<object>)
                    {
                        if (ExtractStepsFromJsonTree(val, out done, out total, out activeTitle, out hasInProgress))
                            return true;
                    }
                }
            }
            else if (node is List<object>)
            {
                var list = (List<object>)node;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    if (ExtractStepsFromJsonTree(list[i], out done, out total, out activeTitle, out hasInProgress))
                        return true;
                }
            }

            return false;
        }

        private static string FindStringByKey(object node, string targetKey, int depth)
        {
            if (depth > 6 || node == null) return null;
            var dict = node as Dictionary<string, object>;
            if (dict != null)
            {
                object v;
                if (dict.TryGetValue(targetKey, out v) && v is string && !string.IsNullOrWhiteSpace((string)v))
                    return ((string)v).Trim();
                foreach (var val in dict.Values)
                {
                    if (val is Dictionary<string, object> || val is List<object>)
                    {
                        string found = FindStringByKey(val, targetKey, depth + 1);
                        if (!string.IsNullOrEmpty(found)) return found;
                    }
                }
            }
            else if (node is List<object>)
            {
                var list = (List<object>)node;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    string found = FindStringByKey(list[i], targetKey, depth + 1);
                    if (!string.IsNullOrEmpty(found)) return found;
                }
            }
            return null;
        }

        // =========================================================================
        // 2) Per-conversation SQLite quick inspect (steps count + status + latest blob)
        // =========================================================================

        private DbQuickCache ReadDbQuickCached(CandidateDb c, bool forceFreshProbe)
        {
            if (!forceFreshProbe)
            {
                lock (_cacheLock)
                {
                    DbQuickCache cached;
                    if (_dbQuickCache.TryGetValue(c.Db.Path, out cached) &&
                        cached.DbSize == c.DbSize && cached.DbMtimeUtc == c.DbMtimeUtc &&
                        cached.WalSize == c.WalSize && cached.WalMtimeUtc == c.WalMtimeUtc &&
                        cached.WalSig == c.WalSig)
                    {
                        return cached;
                    }
                }
            }

            var fresh = new DbQuickCache
            {
                DbSize = c.DbSize,
                DbMtimeUtc = c.DbMtimeUtc,
                WalSize = c.WalSize,
                WalMtimeUtc = c.WalMtimeUtc,
                WalSig = c.WalSig,
            };

            bool failed = false;
            try
            {
                WithReadOnlySqlite(c.Db.Path, conn =>
                {
                    bool hasSteps = TableExists(conn, "steps");
                    if (hasSteps)
                    {
                        using (var st = conn.Prepare("SELECT COUNT(*) FROM steps"))
                        {
                            if (st.Step())
                                fresh.StepCount = (int)Math.Min(int.MaxValue, Math.Max(0, st.GetInt64(0)));
                        }

                        bool hasStatusCol = ColumnExists(conn, "steps", "status");
                        string typeCol = ColumnExists(conn, "steps", "type")
                            ? "type"
                            : (ColumnExists(conn, "steps", "step_type") ? "step_type" : null);
                        string blobCol = ColumnExists(conn, "steps", "step_payload")
                            ? "step_payload"
                            : (ColumnExists(conn, "steps", "data") ? "data" : null);

                        if (hasStatusCol || blobCol != null)
                        {
                            string sel = (hasStatusCol ? "status" : "0") + ", "
                                         + (blobCol != null ? blobCol : "NULL") + ", "
                                         + (typeCol != null ? typeCol : "NULL");
                            string sql = "SELECT " + sel + " FROM steps ORDER BY idx DESC LIMIT 3";
                            using (var st = conn.Prepare(sql))
                            {
                                int rowIndex = 0;
                                bool pendingTerminal = false;
                                bool latestExplicitPlanner = false;
                                while (st.Step())
                                {
                                    long statusVal = hasStatusCol ? st.GetInt64(0) : 0;
                                    byte[] blob = blobCol != null ? st.GetBlob(1) : null;
                                    string stepTypeText = typeCol != null ? (st.GetText(2) ?? "") : "";

                                    bool stepHasToolCall = false;
                                    bool candidateTerminal = false;

                                    if (rowIndex == 0)
                                    {
                                        if (statusVal > 0)
                                            fresh.LatestStepState = MapCortexStepStatus((ulong)statusVal);
                                        if (blob != null && blob.Length > 0)
                                            InspectStepBlob(blob, fresh, isLatestStep: true, out stepHasToolCall, out candidateTerminal);

                                        string typeUpper = stepTypeText.Trim().ToUpperInvariant();
                                        bool isIntermediateStepType = typeUpper == "GENERIC"
                                                                      || typeUpper == "SYSTEM_MESSAGE"
                                                                      || typeUpper == "USER_INPUT"
                                                                      || typeUpper == "TOOL"
                                                                      || typeUpper == "TOOL_RESULT"
                                                                      || typeUpper == "TOOL_RESPONSE"
                                                                      || typeUpper == "FUNCTION_RESPONSE";
                                        latestExplicitPlanner = typeUpper == "PLANNER_RESPONSE";

                                        if (candidateTerminal && !isIntermediateStepType)
                                            pendingTerminal = true;
                                    }
                                    else
                                    {
                                        if (blob != null && blob.Length > 0)
                                            InspectStepBlob(blob, fresh, isLatestStep: false, out stepHasToolCall, out candidateTerminal);

                                        // If the immediately preceding step had a ToolCall and the latest step
                                        // is not explicitly a PLANNER_RESPONSE, the latest DONE step with no tool call
                                        // is a tool-result step rather than a final response.
                                        if (rowIndex == 1 && stepHasToolCall && !latestExplicitPlanner)
                                            pendingTerminal = false;
                                    }
                                    rowIndex++;
                                }

                                if (pendingTerminal)
                                    fresh.LatestStepIsTerminal = true;
                            }
                        }
                    }

                    // Extract workspace URI hint from trajectory_metadata_blob if present
                    if (string.IsNullOrEmpty(fresh.ProjectName) && TableExists(conn, "trajectory_metadata_blob"))
                    {
                        using (var st = conn.Prepare("SELECT data FROM trajectory_metadata_blob LIMIT 1"))
                        {
                            if (st.Step())
                            {
                                byte[] blob = st.GetBlob(0);
                                if (blob != null && blob.Length > 0)
                                {
                                    string uri = ExtractFirstFileUri(blob);
                                    if (!string.IsNullOrEmpty(uri))
                                        fresh.ProjectName = ProjectNameFromUri(uri);
                                }
                            }
                        }
                    }
                });
            }
            catch
            {
                // Ignore transient lock/corrupt DB during quick activity probe.
                failed = true;
            }

            if (!failed)
            {
                lock (_cacheLock)
                {
                    _dbQuickCache[c.Db.Path] = fresh;
                }
                return fresh;
            }

            // Do not cache an empty result definitively when a transient exception occurred;
            // keep the last valid snapshot if available so the next poll retries cleanly.
            lock (_cacheLock)
            {
                DbQuickCache prev;
                if (_dbQuickCache.TryGetValue(c.Db.Path, out prev))
                    return prev;
            }
            return fresh;
        }

        internal static DbStepRunState MapCortexStepStatus(ulong status)
        {
            // Verified against Antigravity cortex.proto CortexStepStatus:
            //   1 = GENERATING/PENDING, 2 = RUNNING, 3 = DONE, 4 = ERROR, 5/6 = CANCELED, 9 = WAITING
            switch (status)
            {
                case 1:
                case 2:
                    return DbStepRunState.Running;
                case 9:
                    return DbStepRunState.Waiting;
                case 3:
                case 4:
                case 5:
                case 6:
                    return DbStepRunState.Done;
                default:
                    return DbStepRunState.Unknown;
            }
        }

        private static void InspectStepBlob(byte[] blob, DbQuickCache target, bool isLatestStep)
        {
            bool stepHasToolCall;
            bool candidateTerminal;
            InspectStepBlob(blob, target, isLatestStep, out stepHasToolCall, out candidateTerminal);
            if (isLatestStep && candidateTerminal)
                target.LatestStepIsTerminal = true;
        }

        private static void InspectStepBlob(
            byte[] blob,
            DbQuickCache target,
            bool isLatestStep,
            out bool stepHasToolCall,
            out bool candidateTerminal)
        {
            stepHasToolCall = false;
            candidateTerminal = false;

            List<ProtoField> fields;
            if (!TryDecodeProtoFields(blob, out fields))
                return;

            // CortexStep.status is field 4 (tag 0x20) in Antigravity 2.0 / agy step_payload protobuf
            if (isLatestStep && target.LatestStepState == DbStepRunState.Unknown)
            {
                ulong protoStatus = GetFieldVarint(fields, 4);
                if (protoStatus > 0)
                    target.LatestStepState = MapCortexStepStatus(protoStatus);
            }

            // StepWrapper.F93 = TaskBoundaryResponse { 1=mode, 2=task_status, 3=task_summary, 4=task_name }
            byte[] tbBytes = GetFieldBytes(fields, 93);
            if (tbBytes != null)
            {
                List<ProtoField> tb;
                if (TryDecodeProtoFields(tbBytes, out tb))
                {
                    string taskName = GetFieldText(tb, 4);
                    string taskStatus = GetFieldText(tb, 2);
                    string mode = GetFieldText(tb, 1);
                    if (string.IsNullOrEmpty(target.TaskTitle) && !string.IsNullOrEmpty(taskName))
                        target.TaskTitle = taskName;
                    if (string.IsNullOrEmpty(target.CurrentAction))
                        target.CurrentAction = FirstNonEmpty(taskStatus, mode);
                }
            }

            // StepWrapper.F5 = TrajectoryStep { 4 = ToolCall { 2=tool_name, 3=arguments_json } }
            byte[] stepContent = GetFieldBytes(fields, 5);
            if (stepContent != null)
            {
                List<ProtoField> sc;
                if (TryDecodeProtoFields(stepContent, out sc))
                {
                    byte[] tcBytes = GetFieldBytes(sc, 4);
                    if (tcBytes != null)
                    {
                        stepHasToolCall = true;
                        List<ProtoField> tc;
                        if (TryDecodeProtoFields(tcBytes, out tc))
                        {
                            string toolName = GetFieldText(tc, 2);
                            string argsJson = GetFieldText(tc, 3);

                            if (isLatestStep)
                            {
                                target.LatestStepHasToolCall = true;
                                if (string.Equals(toolName, "notify_user", StringComparison.OrdinalIgnoreCase))
                                {
                                    target.LatestStepIsTerminal = true;
                                }
                                else if (string.Equals(toolName, "ask_question", StringComparison.OrdinalIgnoreCase))
                                {
                                    if (target.LatestStepState == DbStepRunState.Done || target.LatestStepState == DbStepRunState.Unknown)
                                        target.LatestStepState = DbStepRunState.Waiting;
                                }
                            }

                            if (!string.IsNullOrEmpty(argsJson) && argsJson[0] == '{')
                            {
                                try
                                {
                                    var argsObj = Json.Parse(argsJson) as Dictionary<string, object>;
                                    if (argsObj != null)
                                    {
                                        if (target.TotalSteps == 0 && string.Equals(toolName, "update_steps", StringComparison.OrdinalIgnoreCase))
                                        {
                                            int d, t; string act; bool inP;
                                            if (ExtractStepsFromJsonTree(argsObj, out d, out t, out act, out inP))
                                            {
                                                target.CompletedSteps = d;
                                                target.TotalSteps = t;
                                                target.HasInProgressStep = inP;
                                                if (d >= t && !inP && isLatestStep)
                                                    target.LatestStepIsTerminal = true;
                                                if (string.IsNullOrEmpty(target.CurrentAction) && !string.IsNullOrEmpty(act))
                                                    target.CurrentAction = act;
                                            }
                                        }
                                        if (string.IsNullOrEmpty(target.CurrentAction))
                                        {
                                            string focus = FindStringByKey(argsObj, "focus", 0)
                                                           ?? FindStringByKey(argsObj, "TaskStatus", 0)
                                                           ?? FindStringByKey(argsObj, "toolAction", 0);
                                            if (!string.IsNullOrEmpty(focus))
                                                target.CurrentAction = UnquoteJsonArgString(focus);
                                        }
                                    }
                                }
                                catch { }
                            }
                            if (string.IsNullOrEmpty(target.CurrentAction) && !string.IsNullOrEmpty(toolName))
                            {
                                target.CurrentAction = FriendlyToolAction(toolName);
                            }
                        }
                    }
                }
            }

            // Defer finalizing terminal status to the caller so a DONE step without a tool call
            // (such as a tool-result step following a ToolCall step) is not marked terminal prematurely.
            if (isLatestStep && target.LatestStepState == DbStepRunState.Done && !stepHasToolCall && tbBytes == null)
            {
                candidateTerminal = true;
            }
        }

        // =========================================================================
        // 3) Optional Antigravity IDE state.vscdb trajectorySummaries reader (metadata only)
        // =========================================================================

        private Dictionary<string, SummaryMeta> LoadIdeSummaries()
        {
            if (string.IsNullOrEmpty(_appDataDir))
                return _vscdbSummaries;

            string vscdbPath = Path.Combine(_appDataDir, "Antigravity", "User", "globalStorage", "state.vscdb");
            long size;
            DateTime mtime;
            if (!TryStatSingle(vscdbPath, out size, out mtime) || size <= 0)
                return _vscdbSummaries;

            lock (_cacheLock)
            {
                if (size == _vscdbSize && mtime == _vscdbMtimeUtc)
                    return _vscdbSummaries;
            }

            var parsed = new Dictionary<string, SummaryMeta>(StringComparer.OrdinalIgnoreCase);
            try
            {
                WithReadOnlySqlite(vscdbPath, conn =>
                {
                    if (!TableExists(conn, "ItemTable")) return;
                    using (var st = conn.Prepare("SELECT value FROM ItemTable WHERE key = 'antigravityUnifiedStateSync.trajectorySummaries' LIMIT 1"))
                    {
                        if (st.Step())
                        {
                            string b64 = st.GetText(0);
                            if (!string.IsNullOrEmpty(b64))
                            {
                                ParseUnifiedStateSyncBase64(b64, parsed);
                            }
                        }
                    }
                });
            }
            catch
            {
                // Ignore if IDE DB unavailable or schema changed.
            }

            lock (_cacheLock)
            {
                _vscdbSize = size;
                _vscdbMtimeUtc = mtime;
                _vscdbSummaries = parsed;
            }
            return parsed;
        }

        internal static void ParseUnifiedStateSyncBase64(string base64, Dictionary<string, SummaryMeta> target)
        {
            byte[] raw;
            try { raw = Convert.FromBase64String(base64.Trim()); }
            catch { return; }

            List<ProtoField> rootFields;
            if (!TryDecodeProtoFields(raw, out rootFields))
                return;

            for (int i = 0; i < rootFields.Count; i++)
            {
                if (rootFields[i].Number != 1 || rootFields[i].Bytes == null)
                    continue;
                List<ProtoField> entryFields;
                if (!TryDecodeProtoFields(rootFields[i].Bytes, out entryFields))
                    continue;

                string uuid = GetFieldText(entryFields, 1);
                byte[] wrapperBytes = GetFieldBytes(entryFields, 2);
                if (string.IsNullOrEmpty(uuid) || wrapperBytes == null)
                    continue;

                List<ProtoField> wrapperFields;
                if (!TryDecodeProtoFields(wrapperBytes, out wrapperFields))
                    continue;
                string payloadB64 = GetFieldText(wrapperFields, 1);
                if (string.IsNullOrEmpty(payloadB64))
                    continue;

                byte[] payloadBytes;
                try { payloadBytes = Convert.FromBase64String(payloadB64.Trim()); }
                catch { continue; }

                List<ProtoField> p;
                if (!TryDecodeProtoFields(payloadBytes, out p))
                    continue;

                var meta = new SummaryMeta
                {
                    Title = GetFieldText(p, 1) ?? "",
                    TurnCount = (int)Math.Min(int.MaxValue, GetFieldVarint(p, 2)),
                    IsActive = GetFieldVarint(p, 5) != 0,
                    UpdatedUtc = ParseTimestampField(GetFieldBytes(p, 7)),
                };

                // WorkspaceInfo (F9): F1 = primary_uri
                byte[] wsBytes = GetFieldBytes(p, 9);
                if (wsBytes != null)
                {
                    List<ProtoField> ws;
                    if (TryDecodeProtoFields(wsBytes, out ws))
                    {
                        string uri = GetFieldText(ws, 1);
                        if (!string.IsNullOrEmpty(uri))
                            meta.ProjectName = ProjectNameFromUri(uri);
                    }
                }

                // Latest/previous step blobs (F12 / F14) for TaskBoundaryResponse
                byte[] latestStep = GetFieldBytes(p, 12) ?? GetFieldBytes(p, 14);
                if (latestStep != null)
                {
                    List<ProtoField> sb;
                    if (TryDecodeProtoFields(latestStep, out sb))
                    {
                        byte[] sw = GetFieldBytes(sb, 1);
                        if (sw != null)
                        {
                            var probe = new DbQuickCache();
                            InspectStepBlob(sw, probe, isLatestStep: true);
                            meta.CurrentAction = probe.CurrentAction;
                            if (string.IsNullOrEmpty(meta.Title) && !string.IsNullOrEmpty(probe.TaskTitle))
                                meta.Title = probe.TaskTitle;
                        }
                    }
                }

                target[uuid] = meta;
            }
        }

        // =========================================================================
        // SQLite / Protobuf / File utilities (minimal, zero external deps)
        // =========================================================================

        private static void WithReadOnlySqlite(string dbPath, Action<NativeSqlite.SqliteConnection> work)
        {
            try
            {
                using (var conn = NativeSqlite.OpenReadOnly(dbPath))
                {
                    work(conn);
                }
                return;
            }
            catch (SqliteException ex) when (ex.IsBusyOrLockedOrCantOpen)
            {
                // Copy db (+ wal if present) to temp dir and read safely
            }

            string tmpDir = Path.Combine(Path.GetTempPath(), "ag-act-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tmpDir);
                string dstDb = Path.Combine(tmpDir, Path.GetFileName(dbPath));
                CopyFileShared(dbPath, dstDb);
                if (File.Exists(dbPath + "-wal"))
                    CopyFileShared(dbPath + "-wal", dstDb + "-wal");
                if (File.Exists(dbPath + "-shm"))
                {
                    try { CopyFileShared(dbPath + "-shm", dstDb + "-shm"); } catch { }
                }
                using (var conn = NativeSqlite.OpenReadOnly(dstDb))
                {
                    work(conn);
                }
            }
            finally
            {
                try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
            }
        }

        private static void CopyFileShared(string src, string dst)
        {
            using (var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var output = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                input.CopyTo(output);
            }
        }

        private static bool TableExists(NativeSqlite.SqliteConnection conn, string tableName)
        {
            using (var st = conn.Prepare("SELECT 1 FROM sqlite_master WHERE type='table' AND name='" + tableName.Replace("'", "") + "' LIMIT 1"))
            {
                return st.Step();
            }
        }

        private static bool ColumnExists(NativeSqlite.SqliteConnection conn, string tableName, string colName)
        {
            using (var st = conn.Prepare("PRAGMA table_info('" + tableName.Replace("'", "") + "')"))
            {
                while (st.Step())
                {
                    string name = st.GetText(1);
                    if (string.Equals(name, colName, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        private struct ProtoField
        {
            public uint Number;
            public ulong Varint;
            public byte[] Bytes;
        }

        private static bool TryDecodeProtoFields(byte[] blob, out List<ProtoField> fields)
        {
            fields = new List<ProtoField>();
            if (blob == null || blob.Length == 0) return false;
            int pos = 0;
            int len = blob.Length;
            while (pos < len)
            {
                ulong tag;
                if (!ReadVarint(blob, ref pos, out tag)) return false;
                uint num = (uint)(tag >> 3);
                uint wire = (uint)(tag & 7);
                if (num == 0) return false;

                switch (wire)
                {
                    case 0:
                        ulong v;
                        if (!ReadVarint(blob, ref pos, out v)) return false;
                        fields.Add(new ProtoField { Number = num, Varint = v });
                        break;
                    case 1:
                        if (pos + 8 > len) return false;
                        pos += 8;
                        break;
                    case 2:
                        ulong blen;
                        if (!ReadVarint(blob, ref pos, out blen)) return false;
                        if (blen > (ulong)(len - pos)) return false;
                        int ilen = (int)blen;
                        byte[] slice = new byte[ilen];
                        Buffer.BlockCopy(blob, pos, slice, 0, ilen);
                        pos += ilen;
                        fields.Add(new ProtoField { Number = num, Bytes = slice });
                        break;
                    case 5:
                        if (pos + 4 > len) return false;
                        pos += 4;
                        break;
                    default:
                        return false;
                }
            }
            return true;
        }

        private static bool ReadVarint(byte[] buf, ref int pos, out ulong value)
        {
            value = 0;
            for (int shift = 0; shift < 70; shift += 7)
            {
                if (pos >= buf.Length) return false;
                byte b = buf[pos++];
                value |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return true;
            }
            return false;
        }

        private static byte[] GetFieldBytes(List<ProtoField> fields, uint number)
        {
            for (int i = 0; i < fields.Count; i++)
                if (fields[i].Number == number && fields[i].Bytes != null)
                    return fields[i].Bytes;
            return null;
        }

        private static ulong GetFieldVarint(List<ProtoField> fields, uint number)
        {
            for (int i = fields.Count - 1; i >= 0; i--)
                if (fields[i].Number == number && fields[i].Bytes == null)
                    return fields[i].Varint;
            return 0;
        }

        private static string GetFieldText(List<ProtoField> fields, uint number)
        {
            byte[] b = GetFieldBytes(fields, number);
            if (b == null || b.Length == 0) return null;
            try
            {
                string s = Encoding.UTF8.GetString(b).Trim();
                return s.Length > 0 ? s : null;
            }
            catch { return null; }
        }

        private static DateTime ParseTimestampField(byte[] blob)
        {
            if (blob == null) return DateTime.MinValue;
            List<ProtoField> f;
            if (!TryDecodeProtoFields(blob, out f)) return DateTime.MinValue;
            long sec = (long)GetFieldVarint(f, 1);
            if (sec <= 0 || sec > 4102444800L) return DateTime.MinValue;
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(sec);
        }

        public static string ProjectNameFromUri(string uri)
        {
            if (string.IsNullOrWhiteSpace(uri)) return "";
            try
            {
                string unescaped = Uri.UnescapeDataString(uri.Trim());
                if (unescaped.StartsWith("file:///", StringComparison.OrdinalIgnoreCase))
                    unescaped = unescaped.Substring(8);
                unescaped = unescaped.TrimEnd('/', '\\');
                int slash = Math.Max(unescaped.LastIndexOf('/'), unescaped.LastIndexOf('\\'));
                string last = slash >= 0 ? unescaped.Substring(slash + 1) : unescaped;
                return string.IsNullOrWhiteSpace(last) ? "" : last.Trim();
            }
            catch
            {
                return "";
            }
        }

        private static string ExtractFirstFileUri(byte[] blob)
        {
            try
            {
                int scanLen = Math.Min(blob.Length, 16384);
                string ascii = Encoding.UTF8.GetString(blob, 0, scanLen);
                var m = FileUriRegex.Match(ascii);
                return m.Success ? m.Value : "";
            }
            catch { return ""; }
        }

        private static string FriendlyToolAction(string toolName)
        {
            switch ((toolName ?? "").ToLowerInvariant())
            {
                case "run_command": return "Ejecutando comando en terminal…";
                case "write_to_file":
                case "write_file": return "Escribiendo archivo…";
                case "replace_file_content":
                case "multi_replace_file_content":
                case "edit_file": return "Editando código…";
                case "view_file":
                case "read_file": return "Leyendo archivos del proyecto…";
                case "google_search":
                case "search_web": return "Investigando en la web…";
                case "invoke_subagent": return "Ejecutando subagente…";
                case "browser": return "Interactuando con el navegador…";
                case "notify_user": return "Tarea finalizada · en espera";
                case "ask_question": return "Esperando tu respuesta…";
                default: return "Herramienta: " + toolName;
            }
        }

        private static bool TryStat(
            string dbPath,
            out long dbSize,
            out DateTime dbMtimeUtc,
            out long walSize,
            out DateTime walMtimeUtc,
            out ulong walSig)
        {
            walSize = 0;
            walMtimeUtc = DateTime.MinValue;
            walSig = 0;
            if (!TryStatSingle(dbPath, out dbSize, out dbMtimeUtc))
                return false;
            string walPath = dbPath + "-wal";
            if (TryStatSingle(walPath, out walSize, out walMtimeUtc))
            {
                walSig = TokenScanner.ComputeWalSignature(walPath);
            }
            return true;
        }

        private static bool TryStatSingle(string path, out long size, out DateTime mtimeUtc)
        {
            size = 0;
            mtimeUtc = DateTime.MinValue;
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists) return false;
                size = fi.Length;
                mtimeUtc = fi.LastWriteTimeUtc;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static ulong ComputeFilePrefixHash(string path, long prefixBytes)
        {
            if (prefixBytes <= 0)
                return 0UL;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    int toRead = (int)Math.Min(prefixBytes, fs.Length);
                    if (toRead <= 0)
                        return 0UL;
                    byte[] buf = new byte[toRead];
                    int read = ReadAtMost(fs, buf, toRead);
                    ulong hash = 14695981039346656037UL;
                    hash ^= (ulong)read;
                    hash *= 1099511628211UL;
                    for (int i = 0; i < read; i++)
                    {
                        hash ^= buf[i];
                        hash *= 1099511628211UL;
                    }
                    return hash;
                }
            }
            catch
            {
                return 0UL;
            }
        }

        private static ulong ComputeFileEdgeSignature(string path, int sampleBytes)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long len = fs.Length;
                    if (len <= 0)
                        return 0UL;

                    ulong hash = 14695981039346656037UL;
                    hash ^= (ulong)len;
                    hash *= 1099511628211UL;

                    if (len <= 4096)
                    {
                        byte[] buf = new byte[(int)len];
                        int read = ReadAtMost(fs, buf, buf.Length);
                        for (int i = 0; i < read; i++)
                        {
                            hash ^= buf[i];
                            hash *= 1099511628211UL;
                        }
                        return hash;
                    }

                    int headLen = Math.Min(sampleBytes, (int)len);
                    byte[] sample = new byte[headLen];
                    int r1 = ReadAtMost(fs, sample, headLen);
                    for (int i = 0; i < r1; i++)
                    {
                        hash ^= sample[i];
                        hash *= 1099511628211UL;
                    }

                    long tailPos = Math.Max(headLen, len - sampleBytes);
                    int tailLen = (int)(len - tailPos);
                    if (tailLen > 0)
                    {
                        if (sample.Length < tailLen)
                            sample = new byte[tailLen];
                        fs.Seek(tailPos, SeekOrigin.Begin);
                        int r2 = ReadAtMost(fs, sample, tailLen);
                        for (int i = 0; i < r2; i++)
                        {
                            hash ^= sample[i];
                            hash *= 1099511628211UL;
                        }
                    }

                    return hash;
                }
            }
            catch
            {
                return 0UL;
            }
        }

        private static int ReadAtMost(FileStream fs, byte[] buf, int count)
        {
            int total = 0;
            while (total < count)
            {
                int r = fs.Read(buf, total, count - total);
                if (r <= 0)
                    break;
                total += r;
            }
            return total;
        }

        private static string ReadFileShared(string path, int maxBytes)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                int toRead = (int)Math.Min(maxBytes, fs.Length);
                byte[] buf = new byte[toRead];
                int read = ReadAtMost(fs, buf, toRead);
                int offset = 0;
                if (read >= 3 && buf[0] == 0xEF && buf[1] == 0xBB && buf[2] == 0xBF)
                    offset = 3;
                return Encoding.UTF8.GetString(buf, offset, read - offset);
            }
        }

        private static string ReadFileTailShared(string path, int tailBytes)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long len = fs.Length;
                long start = Math.Max(0, len - tailBytes);
                fs.Seek(start, SeekOrigin.Begin);
                int toRead = (int)(len - start);
                byte[] buf = new byte[toRead];
                int read = ReadAtMost(fs, buf, toRead);
                if (read <= 0)
                    return "";

                int offset = 0;
                if (start > 0)
                {
                    // Skip a potentially truncated leading JSONL line (and any split UTF-8 sequence).
                    int nl = Array.IndexOf(buf, (byte)'\n', 0, read);
                    if (nl >= 0 && nl + 1 < read)
                    {
                        offset = nl + 1;
                    }
                    else
                    {
                        // Single giant line with no newline: discard partial leading UTF-8 continuation bytes.
                        while (offset < read && (buf[offset] & 0xC0) == 0x80)
                            offset++;
                        // Also discard a truncated multi-byte lead byte if it precedes a non-continuation byte.
                        if (offset < read && buf[offset] >= 0xC0 && offset + 1 < read && (buf[offset + 1] & 0xC0) != 0x80)
                            offset++;
                    }
                }
                else if (read >= 3 && buf[0] == 0xEF && buf[1] == 0xBB && buf[2] == 0xBF)
                {
                    offset = 3;
                }

                return Encoding.UTF8.GetString(buf, offset, read - offset);
            }
        }

        private static string FirstNonEmpty(params string[] values)
        {
            for (int i = 0; i < values.Length; i++)
                if (!string.IsNullOrWhiteSpace(values[i]))
                    return values[i].Trim();
            return "";
        }

        private static string ShortId(string id)
        {
            if (string.IsNullOrEmpty(id)) return "local";
            return id.Length <= 8 ? id : id.Substring(0, 8);
        }

        private static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Trim();
            return s.Length <= max ? s : s.Substring(0, max - 1) + "…";
        }
    }
}
