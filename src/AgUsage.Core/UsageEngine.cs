using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace AgUsage.Core
{
    /// <summary>
    /// Orchestrates periodic + reactive quota fetches (via agy CLI) and real-time local
    /// token &amp; project activity monitoring (FileSystemWatchers with 350 ms debounce +
    /// configurable 2 s fast-poll for WAL/brain files).
    /// All I/O runs off the UI thread; single-flight guards prevent overlapping work or crashes.
    /// </summary>
    public sealed class UsageEngine : IDisposable
    {
        private static readonly TimeSpan MinQuotaSpacing = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan OverlayShownThreshold = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan TokenDebounceDelay = TimeSpan.FromMilliseconds(350);
        private static readonly long MinWatcherRebuildTicks = TimeSpan.FromSeconds(5).Ticks;
        private const int WatcherInternalBufferBytes = 64 * 1024;

        private readonly object _stateLock = new object();
        private readonly object _watcherLock = new object();

        private AppSettings _settings;
        private readonly string _homeDir;
        private readonly Func<CancellationToken, Task<QuotaSnapshot>> _quotaFetcher;
        private readonly TokenScanner _scanner;
        private readonly ProjectActivityScanner _activityScanner;

        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly List<FileSystemWatcher> _watchers = new List<FileSystemWatcher>();
        private FileSystemWatcher _parentWatcher;

        private Timer _quotaTimer;
        private Timer _realtimePollTimer;
        private Timer _tokenDebounceTimer;

        private int _quotaRunning;
        private int _tokenRunning;
        private int _tokenPending;
        private int _disposed;
        private long _lastWatcherRebuildUtcTicks;
        private bool _started;
        private bool _hasCompletedFirstScan;
        private long _lastObservedTotalTokens = -1;
        private string _lastActivityFingerprint = "";

        private DateTime _lastQuotaAttemptUtc = DateTime.MinValue;
        private QuotaSnapshot _latestQuota = new QuotaSnapshot();
        private TokenReport _latestTokens = new TokenReport();
        private ActivityReport _rawActivity = new ActivityReport();
        private ActivityReport _latestActivity = new ActivityReport();
        private UpdateInfo _latestUpdates = new UpdateInfo();
        private UsageState _current = new UsageState();

        public event Action<UsageState> StateChanged;
        public event Action DismissedProjectsChanged;

        public UsageState Current
        {
            get
            {
                lock (_stateLock)
                    return _current;
            }
        }

        public UsageEngine(AppSettings settings)
            : this(settings, null, null)
        {
        }

        public UsageEngine(
            AppSettings settings,
            string homeDirOverride,
            Func<CancellationToken, Task<QuotaSnapshot>> quotaFetcherOverride)
        {
            _settings = CloneSettings(settings ?? new AppSettings());
            _homeDir = homeDirOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            _scanner = new TokenScanner(_homeDir);
            _activityScanner = new ProjectActivityScanner(_homeDir, homeDirOverride != null ? "" : null);

            if (quotaFetcherOverride != null)
            {
                _quotaFetcher = quotaFetcherOverride;
            }
            else
            {
                var provider = new AgyCliQuotaProvider(() =>
                {
                    lock (_stateLock)
                        return _settings.AgyPath;
                });
                _quotaFetcher = ct => provider.FetchAsync(ct);
            }
        }

        public void Start()
        {
            lock (_stateLock)
            {
                if (Volatile.Read(ref _disposed) != 0 || _started)
                    return;
                _started = true;

                int quotaMs = GetQuotaIntervalMsLocked();
                int pollMs = GetRealtimePollIntervalMsLocked();

                _quotaTimer = new Timer(_ => SafeTimerCallback(() => TriggerQuotaRefresh(false)), null, quotaMs, quotaMs);
                _realtimePollTimer = new Timer(_ => SafeTimerCallback(() => TriggerTokenAndActivityRescan(userInitiated: false)), null, pollMs, pollMs);
                _tokenDebounceTimer = new Timer(_ => SafeTimerCallback(() => TriggerTokenAndActivityRescan(userInitiated: false)), null, Timeout.Infinite, Timeout.Infinite);
            }

            RebuildWatchers();

            if (Volatile.Read(ref _disposed) != 0)
                return;

            // Immediate initial refresh off the caller thread
            TriggerTokenAndActivityRescan(userInitiated: true);
            TriggerQuotaRefresh(force: true);
        }

        public void RefreshNow()
        {
            if (_disposed != 0)
                return;
            TriggerTokenAndActivityRescan(userInitiated: true);
            TriggerQuotaRefresh(force: true);
        }

        public void NotifyOverlayShown()
        {
            if (_disposed != 0)
                return;

            TriggerTokenAndActivityRescan(userInitiated: false);

            DateTime lastFetch;
            lock (_stateLock)
            {
                lastFetch = _latestQuota.FetchedUtc > _lastQuotaAttemptUtc
                    ? _latestQuota.FetchedUtc
                    : _lastQuotaAttemptUtc;
            }

            if (DateTime.UtcNow - lastFetch > OverlayShownThreshold)
                TriggerQuotaRefresh(force: false);
        }

        public void ApplySettings(AppSettings s)
        {
            if (Volatile.Read(ref _disposed) != 0 || s == null)
                return;

            bool intervalChanged;
            bool pollChanged;
            bool rootsChanged;
            bool modeChanged;
            bool agyPathChanged;
            bool dismissedChanged;
            bool started;
            Timer quotaTimer = null;
            Timer pollTimer = null;
            int quotaMs = 0;
            int pollMs = 0;

            lock (_stateLock)
            {
                if (Volatile.Read(ref _disposed) != 0)
                    return;

                var old = _settings;
                var next = CloneSettings(s);
                next.DismissedCompletedProjects = ProjectDismissalFilter.Prune(next.DismissedCompletedProjects, DateTime.UtcNow);

                intervalChanged = old.QuotaRefreshSeconds != next.QuotaRefreshSeconds;
                pollChanged = old.RealtimePollSeconds != next.RealtimePollSeconds;
                rootsChanged = !ListEquals(old.ExtraHistoryRoots, next.ExtraHistoryRoots);
                modeChanged = old.WeekMode != next.WeekMode;
                agyPathChanged = !string.Equals(old.AgyPath ?? "", next.AgyPath ?? "", StringComparison.Ordinal);
                dismissedChanged = !ProjectDismissalFilter.DictionaryEquals(old.DismissedCompletedProjects, next.DismissedCompletedProjects);

                _settings = next;
                started = _started;

                if (dismissedChanged)
                {
                    List<string> autoReappeared;
                    var filtered = ProjectDismissalFilter.ApplyFilter(_rawActivity, _settings.DismissedCompletedProjects, out autoReappeared);
                    RemoveReappearedLocked(autoReappeared);
                    _latestActivity = filtered;
                    _lastActivityFingerprint = BuildActivityFingerprint(filtered);
                }

                if (intervalChanged && _quotaTimer != null)
                {
                    quotaTimer = _quotaTimer;
                    quotaMs = GetQuotaIntervalMsLocked();
                }

                if (pollChanged && _realtimePollTimer != null)
                {
                    pollTimer = _realtimePollTimer;
                    pollMs = GetRealtimePollIntervalMsLocked();
                }
            }

            if (quotaTimer != null)
            {
                try { quotaTimer.Change(quotaMs, quotaMs); } catch { }
            }

            if (pollTimer != null)
            {
                try { pollTimer.Change(pollMs, pollMs); } catch { }
            }

            if (rootsChanged && started)
                RebuildWatchers();

            if (dismissedChanged)
                PublishState();

            if (rootsChanged || modeChanged)
                TriggerTokenAndActivityRescan(userInitiated: true);

            if (agyPathChanged)
                TriggerQuotaRefresh(force: true);
        }

        public Dictionary<string, DismissedProjectEntry> GetDismissedProjectsSnapshot()
        {
            lock (_stateLock)
            {
                return ProjectDismissalFilter.Clone(_settings.DismissedCompletedProjects);
            }
        }

        public bool DismissProject(string sessionId)
        {
            if (Volatile.Read(ref _disposed) != 0 || string.IsNullOrWhiteSpace(sessionId))
                return false;

            DateTime nowUtc = DateTime.UtcNow;
            bool changed = false;
            lock (_stateLock)
            {
                ProjectActivity target = FindCompletedProjectLocked(sessionId);
                if (target == null)
                    return false;

                if (_settings.DismissedCompletedProjects == null)
                    _settings.DismissedCompletedProjects = new Dictionary<string, DismissedProjectEntry>(StringComparer.OrdinalIgnoreCase);

                _settings.DismissedCompletedProjects[target.SessionId] = ProjectDismissalFilter.CreateEntry(target, nowUtc);
                _settings.DismissedCompletedProjects = ProjectDismissalFilter.Prune(_settings.DismissedCompletedProjects, nowUtc);

                List<string> unused;
                var filtered = ProjectDismissalFilter.ApplyFilter(_rawActivity, _settings.DismissedCompletedProjects, out unused);
                _latestActivity = filtered;
                _lastActivityFingerprint = BuildActivityFingerprint(filtered);
                changed = true;
            }

            if (changed)
            {
                PublishState();
                RaiseDismissedProjectsChanged();
            }
            return changed;
        }

        public int DismissAllCompleted()
        {
            if (Volatile.Read(ref _disposed) != 0)
                return 0;

            DateTime nowUtc = DateTime.UtcNow;
            int dismissedCount = 0;
            lock (_stateLock)
            {
                var source = (_rawActivity != null && _rawActivity.Projects != null)
                    ? _rawActivity.Projects
                    : (_latestActivity != null ? _latestActivity.Projects : null);
                if (source == null || source.Count == 0)
                    return 0;

                if (_settings.DismissedCompletedProjects == null)
                    _settings.DismissedCompletedProjects = new Dictionary<string, DismissedProjectEntry>(StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < source.Count; i++)
                {
                    var p = source[i];
                    if (p == null || p.Status != ProjectActivityStatus.Completed || string.IsNullOrWhiteSpace(p.SessionId))
                        continue;

                    _settings.DismissedCompletedProjects[p.SessionId] = ProjectDismissalFilter.CreateEntry(p, nowUtc);
                    dismissedCount++;
                }

                if (dismissedCount == 0)
                    return 0;

                _settings.DismissedCompletedProjects = ProjectDismissalFilter.Prune(_settings.DismissedCompletedProjects, nowUtc);
                List<string> unused;
                var filtered = ProjectDismissalFilter.ApplyFilter(_rawActivity, _settings.DismissedCompletedProjects, out unused);
                _latestActivity = filtered;
                _lastActivityFingerprint = BuildActivityFingerprint(filtered);
            }

            PublishState();
            RaiseDismissedProjectsChanged();
            return dismissedCount;
        }

        private ProjectActivity FindCompletedProjectLocked(string sessionId)
        {
            var source = (_rawActivity != null && _rawActivity.Projects != null)
                ? _rawActivity.Projects
                : (_latestActivity != null ? _latestActivity.Projects : null);
            if (source == null)
                return null;

            for (int i = 0; i < source.Count; i++)
            {
                var p = source[i];
                if (p != null &&
                    p.Status == ProjectActivityStatus.Completed &&
                    string.Equals(p.SessionId, sessionId, StringComparison.OrdinalIgnoreCase))
                {
                    return p;
                }
            }
            return null;
        }

        private bool RemoveReappearedLocked(List<string> keysToRemove)
        {
            if (keysToRemove == null || keysToRemove.Count == 0 || _settings.DismissedCompletedProjects == null)
                return false;
            bool removed = false;
            for (int i = 0; i < keysToRemove.Count; i++)
            {
                if (_settings.DismissedCompletedProjects.Remove(keysToRemove[i]))
                    removed = true;
            }
            return removed;
        }

        private void RaiseDismissedProjectsChanged()
        {
            Action handler;
            lock (_stateLock)
                handler = DismissedProjectsChanged;
            if (handler != null)
            {
                try { handler(); } catch { }
            }
        }

        public void SetUpdateInfo(UpdateInfo info)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;
            lock (_stateLock)
                _latestUpdates = info ?? new UpdateInfo();
            PublishState();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            try { _cts.Cancel(); } catch { }

            Timer quotaTimer;
            Timer pollTimer;
            Timer debounceTimer;
            lock (_stateLock)
            {
                quotaTimer = _quotaTimer;
                _quotaTimer = null;
                pollTimer = _realtimePollTimer;
                _realtimePollTimer = null;
                debounceTimer = _tokenDebounceTimer;
                _tokenDebounceTimer = null;
            }

            DisposeTimer(quotaTimer);
            DisposeTimer(pollTimer);
            DisposeTimer(debounceTimer);
            ClearWatchers();

            try { _cts.Dispose(); } catch { }
        }

        private int GetQuotaIntervalMsLocked()
        {
            int seconds = _settings.QuotaRefreshSeconds;
            if (seconds < 15) seconds = 15;
            if (seconds > 3600) seconds = 3600;
            return seconds * 1000;
        }

        private int GetRealtimePollIntervalMsLocked()
        {
            int seconds = _settings.RealtimePollSeconds;
            if (seconds < 1) seconds = 1;
            if (seconds > 30) seconds = 30;
            return seconds * 1000;
        }

        private void TriggerQuotaRefresh(bool force)
        {
            if (_disposed != 0)
                return;

            DateTime now = DateTime.UtcNow;
            if (!force)
            {
                lock (_stateLock)
                {
                    if (_lastQuotaAttemptUtc != DateTime.MinValue && (now - _lastQuotaAttemptUtc) < MinQuotaSpacing)
                        return;
                }
            }

            if (Interlocked.CompareExchange(ref _quotaRunning, 1, 0) != 0)
                return;

            lock (_stateLock)
                _lastQuotaAttemptUtc = now;

            PublishState();

            Task.Run(async () =>
            {
                QuotaSnapshot snapshot = null;
                try
                {
                    snapshot = await _quotaFetcher(_cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    snapshot = null;
                }
                catch
                {
                    snapshot = new QuotaSnapshot
                    {
                        Status = QuotaStatus.Error,
                        Error = "Error al consultar la cuota.",
                        FetchedUtc = DateTime.UtcNow,
                    };
                }
                finally
                {
                    if (snapshot != null && _disposed == 0)
                    {
                        DateTime? oldReset;
                        DateTime? newReset;
                        bool modeIsQuotaCycle;

                        lock (_stateLock)
                        {
                            oldReset = _latestQuota.WeeklyResetUtc;
                            _latestQuota = snapshot;
                            newReset = snapshot.WeeklyResetUtc;
                            modeIsQuotaCycle = _settings.WeekMode == WeekMode.QuotaCycle;
                        }

                        Interlocked.Exchange(ref _quotaRunning, 0);
                        PublishState();

                        if (modeIsQuotaCycle && oldReset != newReset)
                            TriggerTokenAndActivityRescan(userInitiated: true);
                    }
                    else
                    {
                        Interlocked.Exchange(ref _quotaRunning, 0);
                        if (_disposed == 0)
                            PublishState();
                    }
                }
            });
        }

        private void TriggerTokenAndActivityRescan(bool userInitiated)
        {
            if (_disposed != 0)
                return;

            if (Interlocked.CompareExchange(ref _tokenRunning, 1, 0) != 0)
            {
                Interlocked.Exchange(ref _tokenPending, 1);
                return;
            }

            if (userInitiated)
                PublishState();

            Task.Run(() =>
            {
                bool shouldReactiveQuotaRefresh = false;
                try
                {
                    do
                    {
                        Interlocked.Exchange(ref _tokenPending, 0);
                        if (_disposed != 0)
                            break;

                        WeekMode mode;
                        List<string> extraRoots;
                        DateTime? weeklyResetUtc;

                        lock (_stateLock)
                        {
                            mode = _settings.WeekMode;
                            extraRoots = new List<string>(_settings.ExtraHistoryRoots);
                            weeklyResetUtc = _latestQuota.WeeklyResetUtc;
                        }

                        DateTime nowUtc = DateTime.UtcNow;
                        DateTime startUtc = WeekWindow.StartUtc(mode, nowUtc, weeklyResetUtc);
                        TokenReport report = _scanner.Scan(startUtc, nowUtc, mode, extraRoots);
                        var sessionStats = _scanner.GetSessionStats();
                        ActivityReport rawActivity = _activityScanner.Scan(nowUtc, extraRoots, sessionStats);

                        bool dataChanged;
                        bool dismissedUpdated = false;
                        lock (_stateLock)
                        {
                            bool tokensDelta = _lastObservedTotalTokens >= 0 && report.TotalTokens > _lastObservedTotalTokens;
                            if (tokensDelta)
                                shouldReactiveQuotaRefresh = true;

                            _rawActivity = rawActivity;
                            List<string> keysToRemove;
                            ActivityReport activity = ProjectDismissalFilter.ApplyFilter(
                                rawActivity,
                                _settings.DismissedCompletedProjects,
                                out keysToRemove);
                            if (RemoveReappearedLocked(keysToRemove))
                            {
                                _settings.DismissedCompletedProjects = ProjectDismissalFilter.Prune(_settings.DismissedCompletedProjects, nowUtc);
                                dismissedUpdated = true;
                            }

                            string actFp = BuildActivityFingerprint(activity);

                            dataChanged = userInitiated
                                          || dismissedUpdated
                                          || !_hasCompletedFirstScan
                                          || report.TotalTokens != _latestTokens.TotalTokens
                                          || report.TodayTokens != _latestTokens.TodayTokens
                                          || report.LastHourTokens != _latestTokens.LastHourTokens
                                          || report.Requests != _latestTokens.Requests
                                          || report.DatabasesFound != _latestTokens.DatabasesFound
                                          || report.DatabasesFailed != _latestTokens.DatabasesFailed
                                          || !string.Equals(actFp, _lastActivityFingerprint, StringComparison.Ordinal);

                            _hasCompletedFirstScan = true;
                            _lastObservedTotalTokens = report.TotalTokens;
                            _lastActivityFingerprint = actFp;
                            _latestTokens = report;
                            _latestActivity = activity;
                        }

                        if (dataChanged)
                            PublishState();
                        if (dismissedUpdated)
                            RaiseDismissedProjectsChanged();
                    }
                    while (Interlocked.CompareExchange(ref _tokenPending, 0, 0) != 0 && _disposed == 0);
                }
                catch
                {
                    // Never crash background thread.
                }
                finally
                {
                    Interlocked.Exchange(ref _tokenRunning, 0);
                    if (userInitiated && _disposed == 0)
                        PublishState();
                }

                // When new tokens are detected in local history, proactively refresh quota (respecting 10s min spacing).
                if (shouldReactiveQuotaRefresh && _disposed == 0)
                    TriggerQuotaRefresh(force: false);
            });
        }

        public static string BuildActivityFingerprint(ActivityReport act)
        {
            if (act == null || act.Projects == null || act.Projects.Count == 0)
                return "0:0";
            var sb = new System.Text.StringBuilder(384);
            sb.Append(act.RunningCount).Append(':').Append(act.Projects.Count);
            for (int i = 0; i < act.Projects.Count; i++)
            {
                var p = act.Projects[i];
                if (p == null) continue;
                sb.Append('|').Append(p.SessionId)
                  .Append(':').Append(p.ParentSessionId)
                  .Append(':').Append((int)p.Status)
                  .Append(':').Append(p.ProjectName)
                  .Append(':').Append(p.TaskTitle)
                  .Append(':').Append(p.ModelDisplay)
                  .Append(':').Append(p.TierDisplay)
                  .Append(':').Append(p.CompletedSteps).Append('/').Append(p.TotalSteps)
                  .Append(':').Append(p.StepCount)
                  .Append(':').Append(p.SessionTokens)
                  .Append(':').Append(p.LastActivityUtc.Ticks)
                  .Append(':').Append(p.CurrentAction);

                int agentCount = p.Agents != null ? p.Agents.Count : 0;
                sb.Append("#A").Append(agentCount);
                if (p.Agents != null)
                {
                    for (int a = 0; a < p.Agents.Count; a++)
                    {
                        var ag = p.Agents[a];
                        if (ag == null) continue;
                        sb.Append(';').Append(ag.SessionId)
                          .Append(',').Append(ag.ParentSessionId)
                          .Append(',').Append(ag.IsSubagent ? '1' : '0')
                          .Append(',').Append(ag.Label)
                          .Append(',').Append((int)ag.Status)
                          .Append(',').Append(ag.ModelDisplay)
                          .Append(',').Append(ag.TierDisplay)
                          .Append(',').Append(ag.LastActivityUtc.Ticks);
                    }
                }
            }
            return sb.ToString();
        }

        private void ScheduleDebouncedTokenRescan()
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;
            Timer timer;
            lock (_stateLock)
            {
                if (Volatile.Read(ref _disposed) != 0)
                    return;
                timer = _tokenDebounceTimer;
            }
            if (timer == null)
                return;
            try
            {
                timer.Change(TokenDebounceDelay, Timeout.InfiniteTimeSpan);
            }
            catch { }
        }

        private void PublishState()
        {
            if (_disposed != 0)
                return;

            UsageState snapshot;
            Action<UsageState> handler;

            lock (_stateLock)
            {
                snapshot = new UsageState
                {
                    Quota = _latestQuota,
                    Tokens = _latestTokens,
                    Activity = _latestActivity,
                    Updates = _latestUpdates,
                    QuotaRefreshing = Volatile.Read(ref _quotaRunning) != 0,
                    TokensRefreshing = Volatile.Read(ref _tokenRunning) != 0,
                    UpdatedUtc = DateTime.UtcNow,
                };
                _current = snapshot;
                handler = StateChanged;
            }

            if (handler != null)
            {
                try
                {
                    handler(snapshot);
                }
                catch { }
            }
        }

        private void RebuildWatchers()
        {
            List<string> extraRoots;
            lock (_stateLock)
            {
                if (Volatile.Read(ref _disposed) != 0)
                    return;
                extraRoots = new List<string>(_settings.ExtraHistoryRoots);
            }

            lock (_watcherLock)
            {
                ClearWatchersLocked();
                if (Volatile.Read(ref _disposed) != 0)
                    return;

                var dirs = HistoryLocator.GetWatchDirectories(_homeDir, extraRoots);
                for (int i = 0; i < dirs.Count; i++)
                {
                    FileSystemWatcher fsw = null;
                    try
                    {
                        fsw = new FileSystemWatcher(dirs[i], "*.db*")
                        {
                            IncludeSubdirectories = false,
                            InternalBufferSize = WatcherInternalBufferBytes,
                            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
                            EnableRaisingEvents = true,
                        };
                        fsw.Changed += OnHistoryFileEvent;
                        fsw.Created += OnHistoryFileEvent;
                        fsw.Deleted += OnHistoryFileEvent;
                        fsw.Renamed += OnHistoryFileRenamed;
                        fsw.Error += OnWatcherError;
                        _watchers.Add(fsw);
                        fsw = null;
                    }
                    catch
                    {
                        try { fsw?.Dispose(); } catch { }
                    }
                }

                // Watch brain directories for live task.md / transcript.jsonl updates
                var brainDirs = ProjectActivityScanner.GetBrainWatchDirectories(_homeDir);
                for (int i = 0; i < brainDirs.Count; i++)
                {
                    FileSystemWatcher bfsw = null;
                    try
                    {
                        bfsw = new FileSystemWatcher(brainDirs[i])
                        {
                            IncludeSubdirectories = true,
                            InternalBufferSize = WatcherInternalBufferBytes,
                            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                            EnableRaisingEvents = true,
                        };
                        bfsw.Changed += OnHistoryFileEvent;
                        bfsw.Created += OnHistoryFileEvent;
                        bfsw.Renamed += OnHistoryFileRenamed;
                        bfsw.Error += OnWatcherError;
                        _watchers.Add(bfsw);
                        bfsw = null;
                    }
                    catch
                    {
                        try { bfsw?.Dispose(); } catch { }
                    }
                }

                string parentGemini = HistoryLocator.GetParentGeminiDir(_homeDir);
                if (parentGemini != null)
                {
                    FileSystemWatcher pfsw = null;
                    try
                    {
                        pfsw = new FileSystemWatcher(parentGemini)
                        {
                            IncludeSubdirectories = false,
                            InternalBufferSize = WatcherInternalBufferBytes,
                            NotifyFilter = NotifyFilters.DirectoryName,
                            EnableRaisingEvents = true,
                        };
                        pfsw.Created += OnParentDirEvent;
                        pfsw.Renamed += OnParentDirRenamed;
                        pfsw.Error += OnParentWatcherError;
                        _parentWatcher = pfsw;
                        pfsw = null;
                    }
                    catch
                    {
                        try { pfsw?.Dispose(); } catch { }
                        _parentWatcher = null;
                    }
                }
            }
        }

        private void OnHistoryFileEvent(object sender, FileSystemEventArgs e)
        {
            ScheduleDebouncedTokenRescan();
        }

        private void OnHistoryFileRenamed(object sender, RenamedEventArgs e)
        {
            ScheduleDebouncedTokenRescan();
        }

        private void OnWatcherError(object sender, ErrorEventArgs e)
        {
            SafeTimerCallback(() =>
            {
                ScheduleDebouncedTokenRescan();
                TryThrottledWatcherRebuild(e != null ? e.GetException() : null);
            });
        }

        private void OnParentWatcherError(object sender, ErrorEventArgs e)
        {
            SafeTimerCallback(() =>
            {
                ScheduleDebouncedTokenRescan();
                TryThrottledWatcherRebuild(e != null ? e.GetException() : null);
            });
        }

        private void TryThrottledWatcherRebuild(Exception ex)
        {
            if (_disposed != 0)
                return;
            // Buffer overflows drop individual notifications but keep the handle alive;
            // triggering a rescan recovers missed events without churning watchers.
            if (ex is InternalBufferOverflowException)
                return;

            long nowTicks = DateTime.UtcNow.Ticks;
            long prevTicks = Interlocked.Read(ref _lastWatcherRebuildUtcTicks);
            if (prevTicks != 0 && nowTicks - prevTicks < MinWatcherRebuildTicks)
                return;
            if (Interlocked.CompareExchange(ref _lastWatcherRebuildUtcTicks, nowTicks, prevTicks) != prevTicks)
                return;

            Task.Run(() =>
            {
                if (_disposed == 0)
                    SafeTimerCallback(RebuildWatchers);
            });
        }

        private void OnParentDirEvent(object sender, FileSystemEventArgs e)
        {
            SafeTimerCallback(() =>
            {
                RebuildWatchers();
                ScheduleDebouncedTokenRescan();
            });
        }

        private void OnParentDirRenamed(object sender, RenamedEventArgs e)
        {
            SafeTimerCallback(() =>
            {
                RebuildWatchers();
                ScheduleDebouncedTokenRescan();
            });
        }

        private void ClearWatchers()
        {
            lock (_watcherLock)
            {
                ClearWatchersLocked();
            }
        }

        private void ClearWatchersLocked()
        {
            for (int i = 0; i < _watchers.Count; i++)
            {
                try
                {
                    _watchers[i].EnableRaisingEvents = false;
                    _watchers[i].Dispose();
                }
                catch { }
            }
            _watchers.Clear();

            if (_parentWatcher != null)
            {
                try
                {
                    _parentWatcher.EnableRaisingEvents = false;
                    _parentWatcher.Dispose();
                }
                catch { }
                _parentWatcher = null;
            }
        }

        private static void DisposeTimer(Timer timer)
        {
            if (timer != null)
            {
                try { timer.Dispose(); } catch { }
            }
        }

        private static void SafeTimerCallback(Action action)
        {
            try
            {
                action();
            }
            catch { }
        }

        private static AppSettings CloneSettings(AppSettings s)
        {
            return new AppSettings
            {
                QuotaRefreshSeconds = s.QuotaRefreshSeconds,
                RealtimePollSeconds = s.RealtimePollSeconds,
                WeekMode = s.WeekMode,
                Hotkey = s.Hotkey,
                SwallowHotkey = s.SwallowHotkey,
                OverlayX = s.OverlayX,
                OverlayY = s.OverlayY,
                HasSavedPosition = s.HasSavedPosition,
                OverlayWidth = s.OverlayWidth,
                OpacityPercent = s.OpacityPercent,
                ScalePercent = s.ScalePercent,
                UiScale = AppSettings.ClampUiScale(s.UiScale),
                ClickThrough = s.ClickThrough,
                Minimized = s.Minimized,
                ShowProjectActivity = s.ShowProjectActivity,
                ShowOnStartup = s.ShowOnStartup,
                StartWithWindows = s.StartWithWindows,
                AutoCheckUpdates = s.AutoCheckUpdates,
                UpdateFeedUrl = s.UpdateFeedUrl ?? "",
                AgyPath = s.AgyPath ?? "",
                ExtraHistoryRoots = s.ExtraHistoryRoots != null ? new List<string>(s.ExtraHistoryRoots) : new List<string>(),
                ShowTokenBreakdown = s.ShowTokenBreakdown,
                Compact = s.Compact,
                DismissedCompletedProjects = ProjectDismissalFilter.Clone(s.DismissedCompletedProjects),
            };
        }

        private static bool ListEquals(List<string> a, List<string> b)
        {
            int ca = a != null ? a.Count : 0;
            int cb = b != null ? b.Count : 0;
            if (ca != cb) return false;
            for (int i = 0; i < ca; i++)
            {
                if (!string.Equals(a[i], b[i], StringComparison.Ordinal))
                    return false;
            }
            return true;
        }
    }
}
