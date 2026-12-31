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
        private const int MaxInspectedConversations = 16;
        private const int MaxHotDbProbes = 8;
        private const int TranscriptTailBytes = 256 * 1024;
        private const int TranscriptHeaderBytes = 64 * 1024;
        private const int TranscriptHeaderHashBytes = 4096;
        private const int MaxFullTranscriptSubagentScanBytes = 2 * 1024 * 1024;
        private const int BrainSignatureSampleBytes = 512;

        private static readonly Regex CheckboxRegex = new Regex(
            @"^\s*[-*+]\s*\[([ xX/])\]\s+(.+)$",
            RegexOptions.Compiled);
        private static readonly Regex FileUriRegex = new Regex(
            @"file:///[^\x00-\x1F""'<>\]\)\s]{2,260}",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex SenderUuidRegex = new Regex(
            @"\bsender=([A-Za-z0-9][A-Za-z0-9_-]*-[A-Za-z0-9_-]+|[0-9a-fA-F]{8,64})\b",
            RegexOptions.Compiled);
        private static readonly Regex CreatedSubagentIdRegex = new Regex(
            "\"conversationId\"\\s*:\\s*\"([A-Za-z0-9][A-Za-z0-9_-]{5,63})\"",
            RegexOptions.Compiled);
        private static readonly Regex UserSettingsModelRegex = new Regex(
            @"changed setting\s+`?Model Selection`?\s+from\s+.+?\s+to\s+(.+?)(?:\.\s+(?:No need|If |Please )|\.(?=\s|$)|</USER_SETTINGS_CHANGE>|\r|\n)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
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
            public int LastCompletedSteps;
            public int LastTotalSteps;
            public ProjectActivityStatus LastStatus;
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
            public string InitialSettingsModelRaw = "";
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
            public string SettingsModelRaw = "";
            public bool SettingsModelIsNewer;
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
            public Dictionary<string, string> SubagentLinks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class RawSessionNode
        {
            public string SessionId = "";
            public string ParentSessionId = "";
            public string SubagentRole = "";
            public string ProjectName = "";
            public bool HasRealProjectName;
            public string TaskTitle = "";
            public string ExplicitTaskTitle = "";
            public string CurrentAction = "";
            public string LastReadableAction = "";
            public string Client = "";
            public string BaseModelDisplay = "";
            public string TierDisplay = "";
            public string FullModelDisplay = "";
            public ProjectActivityStatus Status = ProjectActivityStatus.Idle;
            public int CompletedSteps;
            public int TotalSteps;
            public int StepCount;
            public long SessionTokens;
            public DateTime LastActivityUtc;
            public Dictionary<string, string> SubagentLinks;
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
                var rawNodes = new List<RawSessionNode>(limit + 8);
                int hotProbesUsed = 0;

                for (int i = 0; i < limit; i++)
                {
                    var c = candidates[i];
                    if (string.IsNullOrEmpty(c.Db.SessionId) || !seenSessions.Add(c.Db.SessionId))
                        continue;

                    bool isHot = hotProbesUsed < MaxHotDbProbes &&
                                 ((now - c.LatestWriteUtc).TotalSeconds <= HotDbBypassWindowSeconds || WasSessionRunning(c.Db.SessionId));
                    if (isHot) hotProbesUsed++;

                    var node = BuildRawNodeFromDb(c, isHot, summaries, brainIndex, sessionStats, now);
                    if (node != null)
                        rawNodes.Add(node);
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

                    var node = BuildRawNodeFromBrainOnly(kv.Key, brain, summaries, sessionStats, now, latestBrain);
                    if (node != null)
                    {
                        seenSessions.Add(kv.Key);
                        rawNodes.Add(node);
                    }
                }

                // Pull in any referenced parent sessions present in brainIndex (even if older than 10 min)
                // so active subagents inherit parent workspaceUris/ProjectName and invoke_subagent Role labels.
                var rawById = new Dictionary<string, RawSessionNode>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < rawNodes.Count; i++)
                    rawById[rawNodes[i].SessionId] = rawNodes[i];

                for (int i = 0; i < rawNodes.Count && rawNodes.Count < 64; i++)
                {
                    string pid = rawNodes[i].ParentSessionId;
                    if (string.IsNullOrEmpty(pid) || rawById.ContainsKey(pid))
                        continue;
                    string parentBrainDir;
                    if (!brainIndex.TryGetValue(pid, out parentBrainDir))
                        continue;

                    var pBrain = ParseBrainDir(pid, parentBrainDir);
                    DateTime latestP = pBrain.TranscriptMtimeUtc > pBrain.TaskMtimeUtc ? pBrain.TranscriptMtimeUtc : pBrain.TaskMtimeUtc;
                    if (latestP == DateTime.MinValue)
                        latestP = now.AddMinutes(-(RecentWindowMinutes + 1));

                    var pNode = BuildRawNodeFromBrainOnly(pid, pBrain, summaries, sessionStats, now, latestP);
                    if (pNode != null)
                    {
                        rawById[pNode.SessionId] = pNode;
                        rawNodes.Add(pNode);
                    }
                }

                report.Projects = GroupRawNodesByRoot(rawNodes, rawById);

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

        private RawSessionNode BuildRawNodeFromBrainOnly(
            string sessionId,
            BrainCache brain,
            Dictionary<string, SummaryMeta> summaries,
            Dictionary<string, TokenScanner.SessionQuickStats> sessionStats,
            DateTime now,
            DateTime latestBrain)
        {
            SummaryMeta meta;
            summaries.TryGetValue(sessionId, out meta);
            ProjectActivityStatus rawActiveStatus = ClassifyStatus(
                quick: null,
                brain: brain,
                completed: brain.CompletedSteps,
                total: brain.TotalSteps,
                hasInProgress: brain.HasInProgressStep,
                ageSec: 0);
            DateTime effectiveWrite = UpdateChangeTrack(
                sessionId,
                0,
                0,
                0,
                0,
                brain.TaskSize,
                brain.TaskSig,
                brain.TranscriptSize,
                brain.TranscriptSig,
                brain.CompletedSteps,
                brain.TotalSteps,
                rawActiveStatus,
                latestBrain,
                now);
            double ageSec = Math.Max(0, (now - effectiveWrite).TotalSeconds);

            var status = ClassifyStatus(
                quick: null,
                brain: brain,
                completed: brain.CompletedSteps,
                total: brain.TotalSteps,
                hasInProgress: brain.HasInProgressStep,
                ageSec: ageSec);

            SetSessionWasRunning(sessionId, status == ProjectActivityStatus.Running);

            string realProj = FirstNonEmpty(
                meta != null ? meta.ProjectName : "",
                brain.WorkspaceName);
            string projName = !string.IsNullOrEmpty(realProj) ? realProj : "Proyecto local";

            string action = ResolveActionText(status, brain, null, meta, brain.CompletedSteps, brain.TotalSteps);

            long sessTokens = 0;
            string dbLatestModel = "";
            TokenScanner.SessionQuickStats st;
            if (sessionStats != null && sessionStats.TryGetValue(sessionId, out st))
            {
                sessTokens = st.TotalTokens;
                dbLatestModel = st.LatestModel ?? "";
            }

            string baseModel, tier, fullModel;
            ResolveModelAndTier(brain, dbLatestModel, out baseModel, out tier, out fullModel);

            string explicitTitle = FirstNonEmpty(brain.TaskTitle, meta != null ? meta.Title : "");
            string lastReadableAction = FirstNonEmpty(brain.CurrentAction, meta != null ? meta.CurrentAction : "");

            return new RawSessionNode
            {
                SessionId = sessionId,
                ParentSessionId = brain.ParentSessionId ?? "",
                ProjectName = Truncate(projName, 44),
                HasRealProjectName = !string.IsNullOrEmpty(realProj),
                TaskTitle = Truncate(FirstNonEmpty(explicitTitle, ShortId(sessionId)), 72),
                ExplicitTaskTitle = Truncate(explicitTitle, 72),
                CurrentAction = Truncate(action, 88),
                LastReadableAction = Truncate(lastReadableAction, 88),
                Client = "App",
                BaseModelDisplay = baseModel,
                TierDisplay = tier,
                FullModelDisplay = fullModel,
                Status = status,
                CompletedSteps = brain.CompletedSteps,
                TotalSteps = brain.TotalSteps,
                SessionTokens = sessTokens,
                LastActivityUtc = effectiveWrite,
                SubagentLinks = brain.SubagentLinks,
            };
        }

        private RawSessionNode BuildRawNodeFromDb(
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

            // Evaluate status without age so residual DB/WAL writes on already-Completed
            // sessions (including those older than 10 min) are reliably recognized.
            ProjectActivityStatus rawActiveStatus = ClassifyStatus(quick, brain, completed, total, hasInProgress, 0);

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
                completed,
                total,
                rawActiveStatus,
                lastAct,
                nowUtc);

            double ageSec = Math.Max(0, (nowUtc - effectiveWrite).TotalSeconds);

            ProjectActivityStatus status = ClassifyStatus(quick, brain, completed, total, hasInProgress, ageSec);
            SetSessionWasRunning(sid, status == ProjectActivityStatus.Running);

            string realProj = FirstNonEmpty(
                meta != null ? meta.ProjectName : "",
                quick.ProjectName,
                brain != null ? brain.WorkspaceName : "");
            string projectName = !string.IsNullOrEmpty(realProj)
                ? realProj
                : ("Antigravity " + (string.IsNullOrEmpty(c.Db.Client) ? "Local" : c.Db.Client));

            string explicitTitle = FirstNonEmpty(
                meta != null ? meta.Title : "",
                brain != null ? brain.TaskTitle : "",
                quick.TaskTitle);
            string taskTitle = FirstNonEmpty(
                explicitTitle,
                "Sesión " + ShortId(sid));

            string currentAction = ResolveActionText(status, brain, quick, meta, completed, total);
            string lastReadableAction = FirstNonEmpty(
                brain != null ? brain.CurrentAction : "",
                quick.CurrentAction,
                meta != null ? meta.CurrentAction : "");

            long sessTokens = 0;
            string dbLatestModel = "";
            TokenScanner.SessionQuickStats st;
            if (sessionStats != null && sessionStats.TryGetValue(sid, out st))
            {
                sessTokens = st.TotalTokens;
                dbLatestModel = st.LatestModel ?? "";
            }

            string baseModel, tier, fullModel;
            ResolveModelAndTier(brain, dbLatestModel, out baseModel, out tier, out fullModel);

            int stepCount = Math.Max(quick.StepCount, meta != null ? meta.TurnCount : 0);

            return new RawSessionNode
            {
                SessionId = sid,
                ParentSessionId = brain != null ? (brain.ParentSessionId ?? "") : "",
                ProjectName = Truncate(projectName, 44),
                HasRealProjectName = !string.IsNullOrEmpty(realProj),
                TaskTitle = Truncate(taskTitle, 72),
                ExplicitTaskTitle = Truncate(explicitTitle, 72),
                CurrentAction = Truncate(currentAction, 88),
                LastReadableAction = Truncate(lastReadableAction, 88),
                Client = c.Db.Client ?? "",
                BaseModelDisplay = baseModel,
                TierDisplay = tier,
                FullModelDisplay = fullModel,
                Status = status,
                CompletedSteps = completed,
                TotalSteps = total,
                StepCount = stepCount,
                SessionTokens = sessTokens,
                LastActivityUtc = effectiveWrite,
                SubagentLinks = brain != null ? brain.SubagentLinks : null,
            };
        }

        private static void ResolveModelAndTier(
            BrainCache brain,
            string dbLatestModel,
            out string baseModel,
            out string tier,
            out string fullModel)
        {
            baseModel = "";
            tier = "";
            fullModel = "";

            string brainModelRaw = brain != null ? (brain.ModelRaw ?? "") : "";
            string settingsRaw = brain != null ? (brain.SettingsModelRaw ?? "") : "";
            bool settingsNewer = brain != null && brain.SettingsModelIsNewer;

            if (settingsNewer && !string.IsNullOrWhiteSpace(settingsRaw))
            {
                ModelNames.SplitBaseAndTier(settingsRaw, out baseModel, out tier);
            }
            else if (!string.IsNullOrWhiteSpace(brainModelRaw))
            {
                ModelNames.SplitBaseAndTier(brainModelRaw, out baseModel, out tier);
                // If PLANNER_RESPONSE model had no tier suffix, inherit tier from <USER_SETTINGS_CHANGE>
                // strictly when it names the exact same base model (never invent a tier).
                if (string.IsNullOrEmpty(tier) && !string.IsNullOrWhiteSpace(settingsRaw))
                {
                    string sBase, sTier;
                    ModelNames.SplitBaseAndTier(settingsRaw, out sBase, out sTier);
                    if (!string.IsNullOrEmpty(sTier) &&
                        string.Equals(sBase, baseModel, StringComparison.OrdinalIgnoreCase))
                    {
                        tier = sTier;
                    }
                }
            }
            else if (!string.IsNullOrWhiteSpace(settingsRaw))
            {
                ModelNames.SplitBaseAndTier(settingsRaw, out baseModel, out tier);
            }
            else if (!string.IsNullOrWhiteSpace(dbLatestModel))
            {
                ModelNames.SplitBaseAndTier(dbLatestModel, out baseModel, out tier);
            }

            if (!string.IsNullOrEmpty(baseModel))
            {
                fullModel = !string.IsNullOrEmpty(tier)
                    ? baseModel + " (" + tier + ")"
                    : baseModel;
            }
        }

        private static int StatusRank(ProjectActivityStatus st)
        {
            switch (st)
            {
                case ProjectActivityStatus.Running: return 4;
                case ProjectActivityStatus.Waiting: return 3;
                case ProjectActivityStatus.Completed: return 2;
                case ProjectActivityStatus.Recent: return 1;
                default: return 0;
            }
        }

        private static List<ProjectActivity> GroupRawNodesByRoot(
            List<RawSessionNode> nodes,
            Dictionary<string, RawSessionNode> byId)
        {
            var result = new List<ProjectActivity>();
            if (nodes == null || nodes.Count == 0)
                return result;

            // 1. Bidirectional correlation: parent invoke_subagent -> conversationId fills missing
            //    ParentSessionId and enriches child SubagentRole label.
            for (int i = 0; i < nodes.Count; i++)
            {
                var parent = nodes[i];
                if (parent.SubagentLinks == null || parent.SubagentLinks.Count == 0)
                    continue;
                foreach (var kv in parent.SubagentLinks)
                {
                    RawSessionNode child;
                    if (!byId.TryGetValue(kv.Key, out child))
                        continue;
                    if (string.Equals(child.SessionId, parent.SessionId, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (string.IsNullOrEmpty(child.ParentSessionId))
                        child.ParentSessionId = parent.SessionId;
                    if (string.IsNullOrEmpty(child.SubagentRole) && !string.IsNullOrWhiteSpace(kv.Value))
                        child.SubagentRole = Truncate(kv.Value.Trim(), 32);
                }
            }

            // 2. Group nodes by resolved root conversation UUID (with cycle guard).
            var groups = new Dictionary<string, List<RawSessionNode>>(StringComparer.OrdinalIgnoreCase);
            var groupOrder = new List<string>();
            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                string rootId = ResolveRootSessionId(n, byId);
                List<RawSessionNode> list;
                if (!groups.TryGetValue(rootId, out list))
                {
                    list = new List<RawSessionNode>();
                    groups[rootId] = list;
                    groupOrder.Add(rootId);
                }
                list.Add(n);
            }

            // 3. Build one ProjectActivity per root group, propagating workspaceUris/ProjectName
            //    from root/parent down to children that don't carry one.
            for (int g = 0; g < groupOrder.Count; g++)
            {
                string rootId = groupOrder[g];
                var members = groups[rootId];
                if (members.Count == 0)
                    continue;

                RawSessionNode rootNode = null;
                for (int i = 0; i < members.Count; i++)
                {
                    if (string.Equals(members[i].SessionId, rootId, StringComparison.OrdinalIgnoreCase))
                    {
                        rootNode = members[i];
                        break;
                    }
                }
                if (rootNode == null)
                    rootNode = members[0];

                // Propagate workspace/project name parent -> child (and fallback child -> root if root lacked one)
                string groupRealProject = rootNode.HasRealProjectName ? rootNode.ProjectName : "";
                if (string.IsNullOrEmpty(groupRealProject))
                {
                    for (int i = 0; i < members.Count; i++)
                    {
                        if (members[i].HasRealProjectName && !string.IsNullOrEmpty(members[i].ProjectName))
                        {
                            groupRealProject = members[i].ProjectName;
                            break;
                        }
                    }
                }

                for (int i = 0; i < members.Count; i++)
                {
                    if (!members[i].HasRealProjectName)
                    {
                        string inherited = InheritProjectNameFromAncestors(members[i], byId);
                        string chosen = FirstNonEmpty(inherited, groupRealProject);
                        if (!string.IsNullOrEmpty(chosen))
                        {
                            members[i].ProjectName = chosen;
                            members[i].HasRealProjectName = true;
                        }
                    }
                }

                var agents = new List<AgentActivity>(members.Count);
                ProjectActivityStatus bestStatus = ProjectActivityStatus.Idle;
                RawSessionNode mostActive = rootNode;
                DateTime maxLastAct = rootNode.LastActivityUtc;
                long totalTokens = 0;
                int totalStepCount = 0;
                RawSessionNode progressSource = rootNode.TotalSteps > 0 ? rootNode : null;

                var unnamedOrder = new List<RawSessionNode>(members);
                unnamedOrder.Sort((a, b) => string.Compare(a.SessionId, b.SessionId, StringComparison.OrdinalIgnoreCase));
                var fallbackNumbers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                int nextSubNumber = 1;
                for (int i = 0; i < unnamedOrder.Count; i++)
                {
                    var u = unnamedOrder[i];
                    bool uIsSub = !string.Equals(u.SessionId, rootId, StringComparison.OrdinalIgnoreCase)
                                  || !string.IsNullOrEmpty(u.ParentSessionId);
                    if (!uIsSub) continue;
                    string probe1 = AgentActivity.ResolveHumanLabel(
                        u.ExplicitTaskTitle,
                        u.SubagentRole,
                        u.LastReadableAction,
                        u.SessionId,
                        isSubagent: true,
                        subagentNumber: 1);
                    string probe2 = AgentActivity.ResolveHumanLabel(
                        u.ExplicitTaskTitle,
                        u.SubagentRole,
                        u.LastReadableAction,
                        u.SessionId,
                        isSubagent: true,
                        subagentNumber: 2);
                    if (probe1 == "Subagente #1" && probe2 == "Subagente #2")
                    {
                        fallbackNumbers[u.SessionId] = nextSubNumber++;
                    }
                }

                for (int i = 0; i < members.Count; i++)
                {
                    var m = members[i];
                    bool isSub = !string.Equals(m.SessionId, rootId, StringComparison.OrdinalIgnoreCase)
                                 || !string.IsNullOrEmpty(m.ParentSessionId);
                    int subNum;
                    if (!fallbackNumbers.TryGetValue(m.SessionId, out subNum))
                        subNum = 1;

                    string humanLabel = AgentActivity.ResolveHumanLabel(
                        m.ExplicitTaskTitle,
                        m.SubagentRole,
                        m.LastReadableAction,
                        m.SessionId,
                        isSub,
                        subNum);

                    agents.Add(new AgentActivity
                    {
                        SessionId = m.SessionId,
                        ParentSessionId = m.ParentSessionId ?? "",
                        IsSubagent = isSub,
                        Label = humanLabel,
                        Status = m.Status,
                        ModelDisplay = m.BaseModelDisplay ?? "",
                        TierDisplay = m.TierDisplay ?? "",
                        LastActivityUtc = m.LastActivityUtc,
                    });

                    if (StatusRank(m.Status) > StatusRank(bestStatus))
                        bestStatus = m.Status;

                    if (StatusRank(m.Status) > StatusRank(mostActive.Status) ||
                        (StatusRank(m.Status) == StatusRank(mostActive.Status) && m.LastActivityUtc > mostActive.LastActivityUtc))
                    {
                        mostActive = m;
                    }

                    if (m.LastActivityUtc > maxLastAct)
                        maxLastAct = m.LastActivityUtc;

                    totalTokens += m.SessionTokens;
                    totalStepCount += m.StepCount;

                    if (progressSource == null && m.TotalSteps > 0)
                        progressSource = m;
                }

                // Sort agents: most active status first, then newest activity, then parent before subagent.
                agents.Sort((a, b) =>
                {
                    int rs = StatusRank(b.Status).CompareTo(StatusRank(a.Status));
                    if (rs != 0) return rs;
                    int rt = b.LastActivityUtc.CompareTo(a.LastActivityUtc);
                    if (rt != 0) return rt;
                    return (a.IsSubagent ? 1 : 0).CompareTo(b.IsSubagent ? 1 : 0);
                });

                string primaryFullModel = !string.IsNullOrEmpty(rootNode.FullModelDisplay)
                    ? rootNode.FullModelDisplay
                    : (mostActive.FullModelDisplay ?? "");
                string primaryTier = !string.IsNullOrEmpty(rootNode.FullModelDisplay)
                    ? (rootNode.TierDisplay ?? "")
                    : (mostActive.TierDisplay ?? "");

                string action = bestStatus == ProjectActivityStatus.Running
                    ? FirstNonEmpty(mostActive.CurrentAction, rootNode.CurrentAction)
                    : FirstNonEmpty(rootNode.CurrentAction, mostActive.CurrentAction);

                result.Add(new ProjectActivity
                {
                    SessionId = rootNode.SessionId,
                    ParentSessionId = rootNode.ParentSessionId ?? "",
                    ProjectName = !string.IsNullOrEmpty(groupRealProject) ? groupRealProject : rootNode.ProjectName,
                    TaskTitle = rootNode.TaskTitle,
                    CurrentAction = action,
                    Client = rootNode.Client,
                    ModelDisplay = primaryFullModel,
                    TierDisplay = primaryTier,
                    Status = bestStatus,
                    CompletedSteps = progressSource != null ? progressSource.CompletedSteps : 0,
                    TotalSteps = progressSource != null ? progressSource.TotalSteps : 0,
                    StepCount = totalStepCount,
                    SessionTokens = totalTokens,
                    LastActivityUtc = maxLastAct,
                    Agents = agents,
                });
            }

            // Sort projects: Running first, then Waiting, then Completed/Recent by most recent timestamp.
            result.Sort((a, b) =>
            {
                int ra = a.IsRunning ? 2 : (a.Status == ProjectActivityStatus.Waiting ? 1 : 0);
                int rb = b.IsRunning ? 2 : (b.Status == ProjectActivityStatus.Waiting ? 1 : 0);
                int sc = rb.CompareTo(ra);
                if (sc != 0) return sc;
                return b.LastActivityUtc.CompareTo(a.LastActivityUtc);
            });

            return result;
        }

        private static string ResolveRootSessionId(RawSessionNode node, Dictionary<string, RawSessionNode> byId)
        {
            string current = node.SessionId;
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            visited.Add(current);

            for (int depth = 0; depth < 8; depth++)
            {
                RawSessionNode curNode;
                if (!byId.TryGetValue(current, out curNode) || string.IsNullOrEmpty(curNode.ParentSessionId))
                    return current;
                string pid = curNode.ParentSessionId;
                if (!visited.Add(pid))
                    return current;
                if (!byId.ContainsKey(pid))
                    return current;
                current = pid;
            }
            return current;
        }

        private static string InheritProjectNameFromAncestors(RawSessionNode node, Dictionary<string, RawSessionNode> byId)
        {
            string pid = node.ParentSessionId;
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            visited.Add(node.SessionId);

            for (int depth = 0; depth < 8 && !string.IsNullOrEmpty(pid); depth++)
            {
                if (!visited.Add(pid))
                    break;
                RawSessionNode anc;
                if (!byId.TryGetValue(pid, out anc))
                    break;
                if (anc.HasRealProjectName && !string.IsNullOrEmpty(anc.ProjectName))
                    return anc.ProjectName;
                pid = anc.ParentSessionId;
            }
            return "";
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
            int completedSteps,
            int totalSteps,
            ProjectActivityStatus rawActiveStatus,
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
                        LastCompletedSteps = completedSteps,
                        LastTotalSteps = totalSteps,
                        LastStatus = rawActiveStatus,
                        LastObservedChangeUtc = fileMtimeUtc,
                    };
                    _changeTrack[sessionId] = tr;
                    return fileMtimeUtc;
                }

                bool progressChanged = tr.LastCompletedSteps != completedSteps
                                    || tr.LastTotalSteps != totalSteps;
                bool transcriptChanged = tr.LastTranscriptSize != transcriptSize
                                      || tr.LastTranscriptSig != transcriptSig;
                bool returnedToActive = rawActiveStatus == ProjectActivityStatus.Running
                                     || rawActiveStatus == ProjectActivityStatus.Waiting;

                // Ignore residual DB/WAL writes or timestamp touches on already-Completed
                // conversations when there is no real progress, transcript change, or return
                // to Running/Waiting — prevents stale projects jumping to "Finalizado · hace 5 s".
                if (tr.LastStatus == ProjectActivityStatus.Completed
                    && !progressChanged
                    && !transcriptChanged
                    && !returnedToActive)
                {
                    tr.LastDbSize = dbSize;
                    tr.LastWalSize = walSize;
                    tr.LastWalSig = walSig;
                    tr.LastStepCount = stepCount;
                    tr.LastTaskSize = taskSize;
                    tr.LastTaskSig = taskSig;
                    return tr.LastObservedChangeUtc;
                }

                bool changed = tr.LastDbSize != dbSize
                            || tr.LastWalSize != walSize
                            || tr.LastWalSig != walSig
                            || tr.LastStepCount != stepCount
                            || tr.LastTaskSize != taskSize
                            || tr.LastTaskSig != taskSig
                            || tr.LastTranscriptSize != transcriptSize
                            || tr.LastTranscriptSig != transcriptSig
                            || progressChanged
                            || tr.LastStatus != rawActiveStatus;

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
                    tr.LastCompletedSteps = completedSteps;
                    tr.LastTotalSteps = totalSteps;
                    tr.LastStatus = rawActiveStatus;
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

            BrainCache previousCached = null;
            lock (_cacheLock)
            {
                BrainCache cached;
                if (_brainCache.TryGetValue(sessionId, out cached))
                {
                    if (cached.TaskSize == taskSize && cached.TaskMtimeUtc == taskMtime && cached.TaskSig == taskSig &&
                        cached.TranscriptSize == trSize && cached.TranscriptMtimeUtc == trMtime && cached.TranscriptSig == trSig)
                    {
                        return cached;
                    }
                    previousCached = cached;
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
                        if (string.IsNullOrEmpty(parsed.SettingsModelRaw) && !string.IsNullOrEmpty(header.InitialSettingsModelRaw))
                            parsed.SettingsModelRaw = header.InitialSettingsModelRaw;
                    }

                    // Extract real invoke_subagent -> conversationId (+ Role) links (cached on file change).
                    parsed.SubagentLinks = ExtractSubagentLinks(transcriptPath, trSize, tail, previousCached);
                }
                catch { }
            }

            lock (_cacheLock)
            {
                _brainCache[sessionId] = parsed;
            }
            return parsed;
        }

        private static Dictionary<string, string> ExtractSubagentLinks(
            string transcriptPath,
            long trSize,
            string tailText,
            BrainCache previousCached)
        {
            var links = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (trSize <= 0)
                return links;

            try
            {
                if (trSize <= TranscriptTailBytes)
                {
                    ParseSubagentLinksFromText(tailText, links);
                    return links;
                }

                if (trSize <= MaxFullTranscriptSubagentScanBytes)
                {
                    var pendingRoles = new Queue<string>();
                    using (var fs = new FileStream(transcriptPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                    {
                        string line;
                        while ((line = sr.ReadLine()) != null)
                        {
                            ProcessSubagentLine(line, pendingRoles, links);
                        }
                    }
                    return links;
                }

                // Very large transcripts (> 2 MB): keep any previously discovered links, then scan header + tail.
                if (previousCached != null && previousCached.SubagentLinks != null)
                {
                    foreach (var kv in previousCached.SubagentLinks)
                        links[kv.Key] = kv.Value;
                }
                string headText = ReadFileShared(transcriptPath, TranscriptHeaderBytes);
                ParseSubagentLinksFromText(headText, links);
                ParseSubagentLinksFromText(tailText, links);
            }
            catch { }

            return links;
        }

        public static void ParseSubagentLinksFromText(string text, Dictionary<string, string> links)
        {
            if (string.IsNullOrEmpty(text) || links == null)
                return;
            var pendingRoles = new Queue<string>();
            string[] lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                ProcessSubagentLine(lines[i], pendingRoles, links);
            }
        }

        private static void ProcessSubagentLine(string rawLine, Queue<string> pendingRoles, Dictionary<string, string> links)
        {
            if (string.IsNullOrEmpty(rawLine))
                return;

            bool maybeInvoke = rawLine.IndexOf("invoke_subagent", StringComparison.Ordinal) >= 0;
            bool maybeCreated = rawLine.IndexOf("Created the following subagent", StringComparison.Ordinal) >= 0
                                || (pendingRoles.Count > 0 && rawLine.IndexOf("\"conversationId\"", StringComparison.Ordinal) >= 0);
            if (!maybeInvoke && !maybeCreated)
                return;

            string line = rawLine.Trim();
            if (line.Length < 2 || line[0] != '{')
                return;

            try
            {
                var obj = Json.Parse(line) as Dictionary<string, object>;
                if (obj == null)
                    return;

                string type = (GetTopString(obj, "type") ?? "").ToUpperInvariant();
                if (maybeInvoke && (type == "PLANNER_RESPONSE" || string.IsNullOrEmpty(type)))
                {
                    CollectInvokeSubagentRoles(obj, pendingRoles);
                }

                if (maybeCreated && type != "PLANNER_RESPONSE")
                {
                    string content = GetTopString(obj, "content") ?? "";
                    if (content.IndexOf("Created the following subagent", StringComparison.Ordinal) >= 0 ||
                        (pendingRoles.Count > 0 && content.IndexOf("conversationId", StringComparison.Ordinal) >= 0))
                    {
                        var m = CreatedSubagentIdRegex.Match(content);
                        if (m.Success)
                        {
                            string convId = m.Groups[1].Value;
                            string role = pendingRoles.Count > 0 ? pendingRoles.Dequeue() : "";
                            if (!string.IsNullOrWhiteSpace(convId))
                            {
                                string existing;
                                if (!links.TryGetValue(convId, out existing) || string.IsNullOrEmpty(existing))
                                    links[convId] = (role ?? "").Trim();
                            }
                        }
                    }
                }
            }
            catch { }
        }

        private static void CollectInvokeSubagentRoles(Dictionary<string, object> obj, Queue<string> pendingRoles)
        {
            string[] keys = { "tool_calls", "toolCalls" };
            for (int k = 0; k < keys.Length; k++)
            {
                object val;
                if (!obj.TryGetValue(keys[k], out val) || !(val is List<object>))
                    continue;
                var list = (List<object>)val;
                for (int i = 0; i < list.Count; i++)
                {
                    var call = list[i] as Dictionary<string, object>;
                    if (call == null) continue;
                    string name = UnquoteJsonArgString(GetTopString(call, "name") ?? GetTopString(call, "tool_name") ?? "");
                    if (!string.Equals(name, "invoke_subagent", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string role = "";
                    object argsObj;
                    if (call.TryGetValue("args", out argsObj) && argsObj is Dictionary<string, object>)
                    {
                        var args = (Dictionary<string, object>)argsObj;
                        string rawRole = GetTopString(args, "Role") ?? GetTopString(args, "role") ?? "";
                        role = UnquoteJsonArgString(rawRole) ?? "";
                    }
                    pendingRoles.Enqueue(role.Trim());
                }
            }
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
                        if (string.IsNullOrEmpty(target.InitialSettingsModelRaw))
                            target.InitialSettingsModelRaw = ExtractUserSettingsModelFromJson(obj) ?? "";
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
                    !string.IsNullOrEmpty(target.InitialModelRaw) &&
                    !string.IsNullOrEmpty(target.InitialSettingsModelRaw))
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
            string latestPlannerModel = "";
            int latestPlannerModelIdx = -1;
            string latestFallbackModel = "";
            int latestFallbackModelIdx = -1;
            string latestSettingsModel = "";
            int latestSettingsModelIdx = -1;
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
                            string m = ExtractModelFromJson(lastObj);
                            if (!string.IsNullOrEmpty(m))
                            {
                                string lt = (GetTopString(lastObj, "type") ?? "").ToUpperInvariant();
                                if (lt == "PLANNER_RESPONSE" && latestPlannerModelIdx < 0)
                                {
                                    latestPlannerModel = m;
                                    latestPlannerModelIdx = i;
                                }
                                else if (latestFallbackModelIdx < 0)
                                {
                                    latestFallbackModel = m;
                                    latestFallbackModelIdx = i;
                                }
                            }
                            string sm = ExtractUserSettingsModelFromJson(lastObj);
                            if (!string.IsNullOrEmpty(sm) && latestSettingsModelIdx < 0)
                            {
                                latestSettingsModel = sm;
                                latestSettingsModelIdx = i;
                            }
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
                bool hasModel = latestPlannerModelIdx < 0 &&
                                line.IndexOf("\"model\"", StringComparison.OrdinalIgnoreCase) >= 0;
                bool hasSettingsModel = latestSettingsModelIdx < 0 &&
                                        line.IndexOf("USER_SETTINGS_CHANGE", StringComparison.OrdinalIgnoreCase) >= 0;
                bool hasSender = string.IsNullOrEmpty(target.ParentSessionId) &&
                                 line.IndexOf("sender=", StringComparison.OrdinalIgnoreCase) >= 0;

                if (!hasSteps && !hasFocus && !hasToolAction && !hasWorkspace && !hasModel && !hasSettingsModel && !hasSender)
                    continue;

                try
                {
                    var obj = Json.Parse(line) as Dictionary<string, object>;
                    if (obj == null) continue;

                    if (hasWorkspace)
                        TryExtractWorkspaceFromJson(obj, target);
                    if (hasModel)
                    {
                        string m = ExtractModelFromJson(obj);
                        if (!string.IsNullOrEmpty(m))
                        {
                            string t = (GetTopString(obj, "type") ?? "").ToUpperInvariant();
                            if (t == "PLANNER_RESPONSE" && latestPlannerModelIdx < 0)
                            {
                                latestPlannerModel = m;
                                latestPlannerModelIdx = i;
                            }
                            else if (latestFallbackModelIdx < 0)
                            {
                                latestFallbackModel = m;
                                latestFallbackModelIdx = i;
                            }
                        }
                    }
                    if (hasSettingsModel)
                    {
                        string sm = ExtractUserSettingsModelFromJson(obj);
                        if (!string.IsNullOrEmpty(sm) && latestSettingsModelIdx < 0)
                        {
                            latestSettingsModel = sm;
                            latestSettingsModelIdx = i;
                        }
                    }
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
                    latestPlannerModelIdx >= 0 &&
                    latestSettingsModelIdx >= 0)
                {
                    break;
                }
            }

            if (latestPlannerModelIdx >= 0)
            {
                target.ModelRaw = latestPlannerModel;
                target.SettingsModelIsNewer = latestSettingsModelIdx > latestPlannerModelIdx;
            }
            else if (latestFallbackModelIdx >= 0)
            {
                target.ModelRaw = latestFallbackModel;
                target.SettingsModelIsNewer = latestSettingsModelIdx > latestFallbackModelIdx;
            }
            else if (latestSettingsModelIdx >= 0)
            {
                target.SettingsModelIsNewer = true;
            }

            if (latestSettingsModelIdx >= 0)
                target.SettingsModelRaw = latestSettingsModel;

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

        private static string ExtractUserSettingsModelFromJson(Dictionary<string, object> obj)
        {
            if (obj == null) return null;
            string content = GetTopString(obj, "content");
            if (string.IsNullOrEmpty(content) || content.IndexOf("USER_SETTINGS_CHANGE", StringComparison.OrdinalIgnoreCase) < 0)
                return null;
            var m = UserSettingsModelRegex.Match(content);
            if (!m.Success)
                return null;
            string raw = m.Groups[1].Value.Trim().TrimEnd('.');
            return string.IsNullOrWhiteSpace(raw) ? null : raw;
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
