// Shared data contract (owned by the coordinator). Do not rename public members
// without updating specs/CONTRACT.md and both consumers (engine + overlay UI).
using System;
using System.Collections.Generic;

namespace AgUsage.Core
{
    public enum ModelFamily { Gemini, Claude, Gpt, Other }

    /// <summary>How the "weekly" token window is computed.</summary>
    public enum WeekMode
    {
        /// <summary>From (weekly quota reset - 7 days) to now. Falls back to Rolling7Days when no reset time is known.</summary>
        QuotaCycle = 0,
        /// <summary>Last 7 x 24 hours.</summary>
        Rolling7Days = 1,
        /// <summary>Since Monday 00:00 local time.</summary>
        CalendarWeekMonday = 2,
    }

    public enum QuotaStatus
    {
        Unknown = 0,
        Ok,
        /// <summary>agy.exe not found.</summary>
        CliNotInstalled,
        /// <summary>agy is installed but not signed in / auth error.</summary>
        NotSignedIn,
        /// <summary>Signed in with a Gemini API key: quota not available.</summary>
        ApiKeyMode,
        /// <summary>agy older than v1.5.22 (no `usage` subcommand).</summary>
        CliTooOld,
        Timeout,
        Error,
    }

    public sealed class QuotaBucket
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        /// <summary>"weekly", "5h" or another raw window string; may be empty.</summary>
        public string Window { get; set; } = "";
        public string Description { get; set; } = "";
        /// <summary>0..1 remaining, when reported as a fraction.</summary>
        public double? RemainingFraction { get; set; }
        /// <summary>Remaining count, when reported as an amount instead of a fraction.</summary>
        public double? RemainingAmount { get; set; }
        public DateTime? ResetTimeUtc { get; set; }
        public bool Disabled { get; set; }

        public bool IsWeekly => Window.IndexOf("week", StringComparison.OrdinalIgnoreCase) >= 0
                                || Id.IndexOf("week", StringComparison.OrdinalIgnoreCase) >= 0
                                || Name.IndexOf("week", StringComparison.OrdinalIgnoreCase) >= 0;
        public bool IsFiveHour => Window.Equals("5h", StringComparison.OrdinalIgnoreCase)
                                  || Id.IndexOf("5h", StringComparison.OrdinalIgnoreCase) >= 0
                                  || Name.IndexOf("five hour", StringComparison.OrdinalIgnoreCase) >= 0;
        /// <summary>Used fraction 0..1 (1 - remaining) or null when unknown.</summary>
        public double? UsedFraction => RemainingFraction.HasValue ? Math.Max(0, Math.Min(1, 1 - RemainingFraction.Value)) : (double?)null;
    }

    public sealed class QuotaGroup
    {
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public ModelFamily Family { get; set; } = ModelFamily.Other;
        public List<QuotaBucket> Buckets { get; set; } = new List<QuotaBucket>();
    }

    public sealed class QuotaSnapshot
    {
        public QuotaStatus Status { get; set; } = QuotaStatus.Unknown;
        public List<QuotaGroup> Groups { get; set; } = new List<QuotaGroup>();
        public string Description { get; set; } = "";
        /// <summary>Short human readable (Spanish) error, empty when OK.</summary>
        public string Error { get; set; } = "";
        public DateTime FetchedUtc { get; set; }
        public string CliPath { get; set; } = "";

        /// <summary>Earliest future reset time of any weekly bucket, or null.</summary>
        public DateTime? WeeklyResetUtc
        {
            get
            {
                DateTime? best = null;
                foreach (var g in Groups)
                    foreach (var b in g.Buckets)
                        if (b.IsWeekly && b.ResetTimeUtc.HasValue && (!best.HasValue || b.ResetTimeUtc.Value < best.Value))
                            best = b.ResetTimeUtc;
                return best;
            }
        }
    }

    /// <summary>One model invocation with its token counts, read from local conversation history.</summary>
    public sealed class TokenUsageEvent
    {
        public DateTime TimestampUtc { get; set; }
        public string SessionId { get; set; } = "";
        /// <summary>Normalized model id, e.g. "gemini-3.7-flash-high", "claude-opus-5-5".</summary>
        public string Model { get; set; } = "";
        /// <summary>Client the database belongs to: "App", "CLI", "IDE", "ACP", "Otro".</summary>
        public string Client { get; set; } = "";
        public long InputTokens { get; set; }
        public long OutputTokens { get; set; }
        public long ReasoningTokens { get; set; }
        public long CacheReadTokens { get; set; }
        public long CacheCreationTokens { get; set; }
        /// <summary>input + cacheCreation + cacheRead + output + reasoning.</summary>
        public long TotalTokens => InputTokens + CacheCreationTokens + CacheReadTokens + OutputTokens + ReasoningTokens;
        /// <summary>Stable identity used to de-duplicate copies (response/message id or session:row).</summary>
        public string DedupKey { get; set; } = "";
    }

    public sealed class ModelTokenTotals
    {
        public string Model { get; set; } = "";
        /// <summary>Friendly name, e.g. "Gemini 3.7 Flash (High)", "Claude Opus 5.5".</summary>
        public string DisplayName { get; set; } = "";
        public ModelFamily Family { get; set; } = ModelFamily.Other;
        public long InputTokens { get; set; }
        public long OutputTokens { get; set; }
        public long ReasoningTokens { get; set; }
        public long CacheReadTokens { get; set; }
        public long CacheCreationTokens { get; set; }
        public long TotalTokens => InputTokens + CacheCreationTokens + CacheReadTokens + OutputTokens + ReasoningTokens;
        public int Requests { get; set; }
        public DateTime LastUsedUtc { get; set; }
    }

    public sealed class TokenReport
    {
        public DateTime WindowStartUtc { get; set; }
        public DateTime WindowEndUtc { get; set; }
        public WeekMode Mode { get; set; }
        /// <summary>Sorted by TotalTokens descending.</summary>
        public List<ModelTokenTotals> Models { get; set; } = new List<ModelTokenTotals>();
        public long TotalTokens { get; set; }
        public long TodayTokens { get; set; }
        public long LastHourTokens { get; set; }
        public int Sessions { get; set; }
        public int Requests { get; set; }
        public int DatabasesFound { get; set; }
        public int DatabasesFailed { get; set; }
        public DateTime ScannedUtc { get; set; }
        /// <summary>Non-empty when no history roots exist or scanning failed (Spanish).</summary>
        public string Error { get; set; } = "";
        /// <summary>Tokens per family in the window (Gemini/Claude/Gpt/Other).</summary>
        public Dictionary<ModelFamily, long> FamilyTotals { get; set; } = new Dictionary<ModelFamily, long>();
    }

    public static class AppInfo
    {
        public const string AppVersion = "1.4.1";
        public const string TestedAgyVersion = "1.6.7";
        public const string OfficialReleasesUrl = "https://antigravity.google/api/releases.json";
    }

    public enum ProjectActivityStatus
    {
        Idle = 0,
        Recent = 1,
        Completed = 2,
        Waiting = 3,
        Running = 4,
    }

    /// <summary>Live status, model, and optional reasoning tier for a single parent or subagent session.</summary>
    public sealed class AgentActivity
    {
        public string SessionId { get; set; } = "";
        public string ParentSessionId { get; set; } = "";
        public bool IsSubagent { get; set; }
        /// <summary>Short agent label (Role from invoke_subagent when known, otherwise short session UUID).</summary>
        public string Label { get; set; } = "";
        public ProjectActivityStatus Status { get; set; } = ProjectActivityStatus.Idle;
        /// <summary>Base model display name without tier suffix (e.g. "Gemini Helium").</summary>
        public string ModelDisplay { get; set; } = "";
        /// <summary>Real reasoning/effort tier (e.g. "Low", "Medium", "High", "XHigh"), or empty when absent.</summary>
        public string TierDisplay { get; set; } = "";
        public DateTime LastActivityUtc { get; set; }

        public bool IsRunning => Status == ProjectActivityStatus.Running;

        /// <summary>
        /// Returns true when <paramref name="value"/> looks like a raw session UUID, hex hash,
        /// or fallback "Sesión &lt;hex&gt;" identifier rather than a human-readable label.
        /// </summary>
        public static bool LooksLikeRawId(string value, string sessionId = null)
        {
            if (string.IsNullOrWhiteSpace(value))
                return true;

            string t = value.Trim();
            if (t.Equals("local", StringComparison.OrdinalIgnoreCase))
                return true;

            if (t.StartsWith("Sesión ", StringComparison.OrdinalIgnoreCase) ||
                t.StartsWith("Sesion ", StringComparison.OrdinalIgnoreCase))
            {
                string rest = t.Substring(7).Trim();
                if (LooksLikeHexOrUuid(rest, sessionId))
                    return true;
            }

            if (!string.IsNullOrWhiteSpace(sessionId))
            {
                string sid = sessionId.Trim();
                if (string.Equals(t, sid, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (t.Length >= 6 && sid.StartsWith(t, StringComparison.OrdinalIgnoreCase) && LooksLikeHexOrUuid(t, sid))
                    return true;
            }

            return LooksLikeHexOrUuid(t, null);
        }

        private static bool LooksLikeHexOrUuid(string text, string sessionId)
        {
            if (string.IsNullOrWhiteSpace(text))
                return true;

            string s = text.Trim();
            if (s.IndexOf(' ') >= 0)
                return false;

            // Standard UUID (xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx)
            if (s.Length == 36 && s[8] == '-' && s[13] == '-' && s[18] == '-' && s[23] == '-')
            {
                bool uuidHex = true;
                for (int i = 0; i < s.Length; i++)
                {
                    if (i == 8 || i == 13 || i == 18 || i == 23) continue;
                    if (!IsHexChar(s[i])) { uuidHex = false; break; }
                }
                if (uuidHex)
                    return true;
            }

            // Pure hex id (e.g. "ae3544ce", "1234567890ab")
            int hexCount = 0;
            bool hasDigit = false;
            bool allHexOrDash = true;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '-') continue;
                if (!IsHexChar(c)) { allHexOrDash = false; break; }
                hexCount++;
                if (c >= '0' && c <= '9') hasDigit = true;
            }
            if (allHexOrDash && ((hexCount >= 6 && hasDigit) || hexCount >= 8))
                return true;

            // Prefix of an explicit UUID-like session id
            if (!string.IsNullOrWhiteSpace(sessionId) && s.Length >= 6 &&
                sessionId.Trim().StartsWith(s, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        private static bool IsHexChar(char c)
        {
            return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
        }

        private static bool IsGenericActionFallback(string action)
        {
            if (string.IsNullOrWhiteSpace(action))
                return true;
            string a = action.Trim();
            return a.StartsWith("Detenido", StringComparison.OrdinalIgnoreCase)
                || a.StartsWith("Tarea finalizada", StringComparison.OrdinalIgnoreCase)
                || a.StartsWith("Tarea completada", StringComparison.OrdinalIgnoreCase)
                || a.StartsWith("Procesando paso", StringComparison.OrdinalIgnoreCase)
                || a.StartsWith("Esperando tu respuesta", StringComparison.OrdinalIgnoreCase);
        }

        private static string CleanReadableAction(string action)
        {
            if (string.IsNullOrWhiteSpace(action))
                return "";
            string a = action.Trim().TrimEnd('…', '.').Trim();
            return a.Length <= 36 ? a : a.Substring(0, 35) + "…";
        }

        /// <summary>
        /// Deterministic human-readable agent label resolution:
        /// explicit title -&gt; role/specialist -&gt; readable last tool/action -&gt; "Subagente #N" (or "Agente principal").
        /// Never returns a raw hex hash / SessionId.
        /// </summary>
        public static string ResolveHumanLabel(
            string explicitTitle,
            string role,
            string lastAction,
            string sessionId,
            bool isSubagent,
            int subagentNumber)
        {
            if (!LooksLikeRawId(explicitTitle, sessionId))
            {
                string t = explicitTitle.Trim();
                return t.Length <= 40 ? t : t.Substring(0, 39) + "…";
            }

            if (!LooksLikeRawId(role, sessionId))
            {
                string r = role.Trim();
                return r.Length <= 36 ? r : r.Substring(0, 35) + "…";
            }

            if (!IsGenericActionFallback(lastAction) && !LooksLikeRawId(lastAction, sessionId))
            {
                string act = CleanReadableAction(lastAction);
                if (!string.IsNullOrEmpty(act))
                    return act;
            }

            if (!isSubagent)
                return "Agente principal";

            int n = subagentNumber > 0 ? subagentNumber : 1;
            return "Subagente #" + n;
        }

        /// <summary>
        /// Safe display label for an existing AgentActivity instance, preventing raw SessionId leakage.
        /// </summary>
        public static string ResolveDisplayLabel(AgentActivity agent, int subagentNumber)
        {
            if (agent == null)
                return "Subagente #" + (subagentNumber > 0 ? subagentNumber : 1);

            if (!LooksLikeRawId(agent.Label, agent.SessionId))
                return agent.Label.Trim();

            return ResolveHumanLabel(null, null, null, agent.SessionId, agent.IsSubagent, subagentNumber);
        }
    }

    /// <summary>Live status and task progress of a local Antigravity project/conversation.</summary>
    public sealed class ProjectActivity
    {
        public string SessionId { get; set; } = "";
        /// <summary>Optional parent conversation UUID when this session was spawned as a subagent.</summary>
        public string ParentSessionId { get; set; } = "";
        /// <summary>Workspace / project folder name, e.g. "AGUsageOverlay".</summary>
        public string ProjectName { get; set; } = "";
        /// <summary>Conversation or active task title.</summary>
        public string TaskTitle { get; set; } = "";
        /// <summary>Current in-progress step, focus summary, or latest tool/mode.</summary>
        public string CurrentAction { get; set; } = "";
        public string Client { get; set; } = "";
        public string ModelDisplay { get; set; } = "";
        /// <summary>Real reasoning/effort tier of the primary agent, or empty when absent.</summary>
        public string TierDisplay { get; set; } = "";
        public ProjectActivityStatus Status { get; set; } = ProjectActivityStatus.Idle;
        /// <summary>Completed checklist/plan steps when known (from task.md or update_steps).</summary>
        public int CompletedSteps { get; set; }
        /// <summary>Total checklist/plan steps when known (0 = indeterminate live activity).</summary>
        public int TotalSteps { get; set; }
        /// <summary>Total recorded trajectory steps in the conversation DB.</summary>
        public int StepCount { get; set; }
        /// <summary>Total tokens used in this session.</summary>
        public long SessionTokens { get; set; }
        public DateTime LastActivityUtc { get; set; }
        /// <summary>Parent and correlated subagents belonging to this root project/conversation.</summary>
        public List<AgentActivity> Agents { get; set; } = new List<AgentActivity>();

        public bool IsRunning => Status == ProjectActivityStatus.Running;
        public double? ProgressFraction => TotalSteps > 0
            ? Math.Max(0.0, Math.Min(1.0, (double)CompletedSteps / TotalSteps))
            : (double?)null;

        /// <summary>
        /// Formats the project card header as "ProjectName · Client", omitting a redundant
        /// "· App" suffix when the project name already ends with "App" (case/whitespace-insensitive).
        /// </summary>
        public static string FormatProjectHeader(string projectName, string client)
        {
            string proj = (projectName ?? "").Trim();
            string cli = (client ?? "").Trim();

            if (string.IsNullOrEmpty(proj))
                return cli;
            if (string.IsNullOrEmpty(cli))
                return proj;

            if (cli.Equals("App", StringComparison.OrdinalIgnoreCase) &&
                proj.EndsWith("App", StringComparison.OrdinalIgnoreCase))
            {
                return proj;
            }

            return proj + " · " + cli;
        }
    }

    public sealed class ActivityReport
    {
        /// <summary>Running projects first, then most recently active.</summary>
        public List<ProjectActivity> Projects { get; set; } = new List<ProjectActivity>();
        public int RunningCount { get; set; }
        public DateTime ScannedUtc { get; set; }
    }

    /// <summary>Persisted marker for a completed project session dismissed by the user.</summary>
    public sealed class DismissedProjectEntry
    {
        public DateTime DismissedAtUtc { get; set; }
        public DateTime LastActivityUtc { get; set; }
        public int CompletedSteps { get; set; }
        public int TotalSteps { get; set; }
        public int StepCount { get; set; }
    }

    /// <summary>
    /// Smart dismissal filter for completed projects (net48 + net8.0):
    /// hides dismissed completed sessions until they return to Running or Waiting,
    /// and prunes entries older than 24 h or beyond the 50 most recent.
    /// </summary>
    public static class ProjectDismissalFilter
    {
        public const int MaxEntries = 50;
        public const int MaxAgeHours = 24;

        public static DismissedProjectEntry CreateEntry(ProjectActivity project, DateTime dismissedAtUtc)
        {
            if (project == null)
                return null;
            return new DismissedProjectEntry
            {
                DismissedAtUtc = EnsureUtc(dismissedAtUtc),
                LastActivityUtc = EnsureUtc(project.LastActivityUtc),
                CompletedSteps = Math.Max(0, project.CompletedSteps),
                TotalSteps = Math.Max(0, project.TotalSteps),
                StepCount = Math.Max(0, project.StepCount),
            };
        }

        /// <summary>
        /// Registers the project's primary SessionId and all Completed agent SessionIds
        /// so a sibling subagent cannot re-head a grouped card and make it reappear.
        /// Call <see cref="Prune"/> afterwards to enforce MaxEntries / MaxAgeHours.
        /// </summary>
        public static int RegisterDismissed(
            IDictionary<string, DismissedProjectEntry> target,
            ProjectActivity project,
            DateTime dismissedAtUtc)
        {
            if (target == null || project == null || string.IsNullOrWhiteSpace(project.SessionId))
                return 0;

            string mainSid = project.SessionId.Trim();
            DismissedProjectEntry mainEntry = CreateEntry(project, dismissedAtUtc);
            target[mainSid] = mainEntry;
            int registered = 1;

            if (project.Agents != null && project.Agents.Count > 0)
            {
                DateTime utcDismissed = EnsureUtc(dismissedAtUtc);
                for (int i = 0; i < project.Agents.Count; i++)
                {
                    var ag = project.Agents[i];
                    if (ag == null || ag.Status != ProjectActivityStatus.Completed || string.IsNullOrWhiteSpace(ag.SessionId))
                        continue;

                    string agentSid = ag.SessionId.Trim();
                    if (string.Equals(agentSid, mainSid, StringComparison.OrdinalIgnoreCase))
                        continue;

                    DateTime agentLastUtc = ag.LastActivityUtc != default(DateTime)
                        ? EnsureUtc(ag.LastActivityUtc)
                        : mainEntry.LastActivityUtc;

                    target[agentSid] = new DismissedProjectEntry
                    {
                        DismissedAtUtc = utcDismissed,
                        LastActivityUtc = agentLastUtc,
                        CompletedSteps = mainEntry.CompletedSteps,
                        TotalSteps = mainEntry.TotalSteps,
                        StepCount = mainEntry.StepCount,
                    };
                    registered++;
                }
            }

            return registered;
        }

        public static bool ShouldReappear(ProjectActivity project, DismissedProjectEntry entry)
        {
            if (project == null || entry == null)
                return false;

            return project.Status == ProjectActivityStatus.Running ||
                   project.Status == ProjectActivityStatus.Waiting;
        }

        public static ActivityReport ApplyFilter(
            ActivityReport raw,
            IDictionary<string, DismissedProjectEntry> dismissed,
            out List<string> keysToRemove)
        {
            keysToRemove = null;
            if (raw == null)
                return new ActivityReport();

            if (raw.Projects == null || raw.Projects.Count == 0 || dismissed == null || dismissed.Count == 0)
            {
                return raw;
            }

            var filtered = new List<ProjectActivity>(raw.Projects.Count);
            int runningCount = 0;
            bool anyFilteredOut = false;

            for (int i = 0; i < raw.Projects.Count; i++)
            {
                var p = raw.Projects[i];
                if (p == null)
                {
                    anyFilteredOut = true;
                    continue;
                }

                DismissedProjectEntry entry;
                if (!string.IsNullOrWhiteSpace(p.SessionId) && dismissed.TryGetValue(p.SessionId, out entry) && entry != null)
                {
                    if (ShouldReappear(p, entry))
                    {
                        if (keysToRemove == null)
                            keysToRemove = new List<string>();
                        keysToRemove.Add(p.SessionId);
                        filtered.Add(p);
                        if (p.IsRunning) runningCount++;
                    }
                    else
                    {
                        anyFilteredOut = true;
                    }
                }
                else
                {
                    filtered.Add(p);
                    if (p.IsRunning) runningCount++;
                }
            }

            if (!anyFilteredOut && runningCount == raw.RunningCount)
                return raw;

            return new ActivityReport
            {
                Projects = filtered,
                RunningCount = runningCount,
                ScannedUtc = raw.ScannedUtc,
            };
        }

        public static int CountCompleted(ActivityReport activity)
        {
            if (activity == null || activity.Projects == null)
                return 0;
            int count = 0;
            for (int i = 0; i < activity.Projects.Count; i++)
            {
                var p = activity.Projects[i];
                if (p != null && p.Status == ProjectActivityStatus.Completed)
                    count++;
            }
            return count;
        }

        public static Dictionary<string, DismissedProjectEntry> Prune(
            IDictionary<string, DismissedProjectEntry> source,
            DateTime nowUtc)
        {
            var result = new Dictionary<string, DismissedProjectEntry>(StringComparer.OrdinalIgnoreCase);
            if (source == null || source.Count == 0)
                return result;

            DateTime now = EnsureUtc(nowUtc);
            TimeSpan maxAge = TimeSpan.FromHours(MaxAgeHours);
            var valid = new List<KeyValuePair<string, DismissedProjectEntry>>(source.Count);

            foreach (var kv in source)
            {
                if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null)
                    continue;

                string key = kv.Key.Trim();
                DateTime dismissedUtc = EnsureUtc(kv.Value.DismissedAtUtc);
                if (dismissedUtc == default(DateTime))
                    continue;
                if (now - dismissedUtc > maxAge)
                    continue;

                var copy = new DismissedProjectEntry
                {
                    DismissedAtUtc = dismissedUtc,
                    LastActivityUtc = EnsureUtc(kv.Value.LastActivityUtc),
                    CompletedSteps = Math.Max(0, kv.Value.CompletedSteps),
                    TotalSteps = Math.Max(0, kv.Value.TotalSteps),
                    StepCount = Math.Max(0, kv.Value.StepCount),
                };
                valid.Add(new KeyValuePair<string, DismissedProjectEntry>(key, copy));
            }

            if (valid.Count > MaxEntries)
            {
                valid.Sort((a, b) =>
                {
                    int c = b.Value.DismissedAtUtc.CompareTo(a.Value.DismissedAtUtc);
                    if (c != 0) return c;
                    c = b.Value.LastActivityUtc.CompareTo(a.Value.LastActivityUtc);
                    if (c != 0) return c;
                    return string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase);
                });
            }

            int limit = Math.Min(valid.Count, MaxEntries);
            for (int i = 0; i < limit; i++)
            {
                result[valid[i].Key] = valid[i].Value;
            }
            return result;
        }

        public static Dictionary<string, DismissedProjectEntry> Clone(IDictionary<string, DismissedProjectEntry> source)
        {
            var copy = new Dictionary<string, DismissedProjectEntry>(StringComparer.OrdinalIgnoreCase);
            if (source == null)
                return copy;
            foreach (var kv in source)
            {
                if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null)
                    continue;
                copy[kv.Key.Trim()] = new DismissedProjectEntry
                {
                    DismissedAtUtc = EnsureUtc(kv.Value.DismissedAtUtc),
                    LastActivityUtc = EnsureUtc(kv.Value.LastActivityUtc),
                    CompletedSteps = Math.Max(0, kv.Value.CompletedSteps),
                    TotalSteps = Math.Max(0, kv.Value.TotalSteps),
                    StepCount = Math.Max(0, kv.Value.StepCount),
                };
            }
            return copy;
        }

        public static bool DictionaryEquals(
            IDictionary<string, DismissedProjectEntry> a,
            IDictionary<string, DismissedProjectEntry> b)
        {
            int ca = a != null ? a.Count : 0;
            int cb = b != null ? b.Count : 0;
            if (ca != cb) return false;
            if (ca == 0) return true;

            foreach (var kv in a)
            {
                DismissedProjectEntry other;
                if (!b.TryGetValue(kv.Key, out other) || other == null || kv.Value == null)
                    return false;
                if (EnsureUtc(kv.Value.DismissedAtUtc) != EnsureUtc(other.DismissedAtUtc)
                    || EnsureUtc(kv.Value.LastActivityUtc) != EnsureUtc(other.LastActivityUtc)
                    || kv.Value.CompletedSteps != other.CompletedSteps
                    || kv.Value.TotalSteps != other.TotalSteps
                    || kv.Value.StepCount != other.StepCount)
                {
                    return false;
                }
            }
            return true;
        }

        private static DateTime EnsureUtc(DateTime dt)
        {
            if (dt == default(DateTime))
                return default(DateTime);
            return dt.Kind == DateTimeKind.Utc ? dt : dt.ToUniversalTime();
        }
    }

    public sealed class UpdateInfo
    {
        public bool OverlayUpdateAvailable { get; set; }
        public string LatestOverlayVersion { get; set; } = "";
        public string OverlayInstallerUrl { get; set; } = "";
        public string OverlaySha256 { get; set; } = "";
        public string OverlayReleaseNotes { get; set; } = "";

        public string LocalAgyVersion { get; set; } = "";
        public string LatestAgyVersion { get; set; } = "";
        public string LatestAppVersion { get; set; } = "";
        public string LatestModelRelease { get; set; } = "";
        public bool AgyUpdateAvailable { get; set; }
        public bool NewerAgyThanTested { get; set; }

        public DateTime CheckedUtc { get; set; }
        public string Error { get; set; } = "";

        public bool HasAnyNotice => OverlayUpdateAvailable || AgyUpdateAvailable || NewerAgyThanTested;
    }

    /// <summary>Immutable-ish snapshot pushed to the UI.</summary>
    public sealed class UsageState
    {
        public QuotaSnapshot Quota { get; set; } = new QuotaSnapshot();
        public TokenReport Tokens { get; set; } = new TokenReport();
        public ActivityReport Activity { get; set; } = new ActivityReport();
        public UpdateInfo Updates { get; set; } = new UpdateInfo();
        public bool QuotaRefreshing { get; set; }
        public bool TokensRefreshing { get; set; }
        public DateTime UpdatedUtc { get; set; }

        /// <summary>
        /// Unified header freshness label:
        /// "Actualizando cuota" strictly while QuotaRefreshing is true,
        /// "En vivo" when data is &lt; 15 s old, otherwise "Hace Xs" / "Hace Xm" / "Hace Xh" / "Hace Xd".
        /// </summary>
        public static string FormatFreshness(UsageState state, DateTime nowUtc)
        {
            if (state != null && state.QuotaRefreshing)
                return "Actualizando cuota";

            DateTime updatedUtc = state != null ? state.UpdatedUtc : default(DateTime);
            if (updatedUtc == default(DateTime))
                return "Sin actualizar";

            TimeSpan d = nowUtc - updatedUtc;
            if (d.TotalSeconds < 15.0)
                return "En vivo";
            if (d.TotalSeconds < 60.0)
                return "Hace " + (int)Math.Floor(d.TotalSeconds) + "s";
            if (d.TotalMinutes < 60.0)
                return "Hace " + (int)Math.Floor(d.TotalMinutes) + "m";
            if (d.TotalHours < 24.0)
                return "Hace " + (int)Math.Floor(d.TotalHours) + "h";
            return "Hace " + (int)Math.Floor(d.TotalDays) + "d";
        }
    }

    public enum HotkeyMode
    {
        /// <summary>Both the main-keyboard "+" (VK_OEM_PLUS) and numpad "+" (VK_ADD), no modifiers.</summary>
        PlusAny = 0,
        /// <summary>Only numpad "+" (VK_ADD).</summary>
        NumpadPlus = 1,
        /// <summary>Ctrl + "+" (either key).</summary>
        CtrlPlus = 2,
        /// <summary>Alt + "+" (either key).</summary>
        AltPlus = 3,
    }

    /// <summary>Persisted user settings (%APPDATA%\AGUsageOverlay\settings.json).</summary>
    public sealed class AppSettings
    {
        public int QuotaRefreshSeconds { get; set; } = 30;
        /// <summary>Real-time local token &amp; project activity poll interval in seconds (1..30, default 2).</summary>
        public int RealtimePollSeconds { get; set; } = 2;
        public WeekMode WeekMode { get; set; } = WeekMode.QuotaCycle;
        public HotkeyMode Hotkey { get; set; } = HotkeyMode.PlusAny;
        /// <summary>When true the "+" keystroke is swallowed and not typed into the focused app.</summary>
        public bool SwallowHotkey { get; set; } = false;
        public int OverlayX { get; set; } = -1;
        public int OverlayY { get; set; } = -1;
        /// <summary>True once user dragged the overlay (supports negative multi-monitor coordinates).</summary>
        public bool HasSavedPosition { get; set; } = false;
        /// <summary>Custom logical width in px (0 = auto from BaseWidth * ScalePercent; 260..680).</summary>
        public int OverlayWidth { get; set; } = 0;
        /// <summary>Overall overlay opacity 40..100 (%).</summary>
        public int OpacityPercent { get; set; } = 92;
        /// <summary>Scale 75..180 (%).</summary>
        public int ScalePercent { get; set; } = 100;
        public const float DefaultUiScale = 1.0f;
        public const float MinUiScale = 0.85f;
        public const float MaxUiScale = 1.25f;
        /// <summary>Optional fine UI scale multiplier (0.85..1.25, default 1.0).</summary>
        public float UiScale { get; set; } = DefaultUiScale;

        public static float ClampUiScale(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value) || value <= 0f)
                return DefaultUiScale;
            if (value < MinUiScale) return MinUiScale;
            if (value > MaxUiScale) return MaxUiScale;
            return value;
        }
        public bool ClickThrough { get; set; } = false;
        public bool SnapToEdge { get; set; } = true;
        public bool HoverToPeek { get; set; } = true;
        public bool Minimized { get; set; } = false;
        public bool ShowProjectActivity { get; set; } = true;
        public bool ShowOnStartup { get; set; } = true;
        public bool StartWithWindows { get; set; } = true;
        public bool AutoCheckUpdates { get; set; } = true;
        /// <summary>Optional HTTPS URL for update manifest JSON or GitHub Releases API.</summary>
        public string UpdateFeedUrl { get; set; } = "https://api.github.com/repos/GutsBerserk250/AGUsageOverlay/releases/latest";
        /// <summary>Optional explicit path to agy.exe; empty = auto-detect.</summary>
        public string AgyPath { get; set; } = "";
        /// <summary>Optional extra history roots (each may contain conversations\ or be it).</summary>
        public List<string> ExtraHistoryRoots { get; set; } = new List<string>();
        /// <summary>Show input/output/reasoning/cache split under each model row.</summary>
        public bool ShowTokenBreakdown { get; set; } = true;
        public bool Compact { get; set; } = false;
        /// <summary>Completed project sessions dismissed by the user (max 50 entries, pruned after 24 h).</summary>
        public Dictionary<string, DismissedProjectEntry> DismissedCompletedProjects { get; set; } = new Dictionary<string, DismissedProjectEntry>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Last dismissed overlay update version (normalized, empty = none).</summary>
        public string DismissedOverlayUpdateVersion { get; set; } = "";
        /// <summary>Last dismissed agy CLI update version (normalized, empty = none).</summary>
        public string DismissedAgyUpdateVersion { get; set; } = "";
    }
}
