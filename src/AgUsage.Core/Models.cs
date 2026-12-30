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
        public const string AppVersion = "1.3.0";
        public const string TestedAgyVersion = "1.5.30";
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
    }

    public sealed class ActivityReport
    {
        /// <summary>Running projects first, then most recently active.</summary>
        public List<ProjectActivity> Projects { get; set; } = new List<ProjectActivity>();
        public int RunningCount { get; set; }
        public DateTime ScannedUtc { get; set; }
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
        public bool ClickThrough { get; set; } = false;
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
    }
}
