using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace AgUsage.Core
{
    /// <summary>
    /// Orchestrates periodic quota fetches (via agy CLI) and reactive token history scans
    /// (via FileSystemWatchers with 1.5s debounce + 30s safety timer).
    /// All I/O runs off the UI thread; StateChanged is raised on a background thread.
    /// </summary>
    public sealed class UsageEngine : IDisposable
    {
        private static readonly TimeSpan MinQuotaSpacing = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan OverlayShownThreshold = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan TokenDebounceDelay = TimeSpan.FromMilliseconds(1500);
        private static readonly TimeSpan TokenSafetyInterval = TimeSpan.FromSeconds(30);

        private readonly object _stateLock = new object();
        private readonly object _watcherLock = new object();

        private AppSettings _settings;
        private readonly string _homeDir;
        private readonly Func<CancellationToken, Task<QuotaSnapshot>> _quotaFetcher;
        private readonly TokenScanner _scanner;

        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly List<FileSystemWatcher> _watchers = new List<FileSystemWatcher>();
        private FileSystemWatcher _parentWatcher;

        private Timer _quotaTimer;
        private Timer _tokenSafetyTimer;
        private Timer _tokenDebounceTimer;

        private int _quotaRunning;
        private int _tokenRunning;
        private int _tokenPending;
        private int _disposed;
        private bool _started;

        private DateTime _lastQuotaAttemptUtc = DateTime.MinValue;
        private QuotaSnapshot _latestQuota = new QuotaSnapshot();
        private TokenReport _latestTokens = new TokenReport();
        private UpdateInfo _latestUpdates = new UpdateInfo();
        private UsageState _current = new UsageState();

        public event Action<UsageState> StateChanged;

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
                if (_disposed != 0 || _started)
                    return;
                _started = true;
            }

            RebuildWatchers();

            int quotaMs = GetQuotaIntervalMs();
            _quotaTimer = new Timer(_ => SafeTimerCallback(() => TriggerQuotaRefresh(false)), null, quotaMs, quotaMs);
            _tokenSafetyTimer = new Timer(_ => SafeTimerCallback(TriggerTokenRescan), null, TokenSafetyInterval, TokenSafetyInterval);
            _tokenDebounceTimer = new Timer(_ => SafeTimerCallback(TriggerTokenRescan), null, Timeout.Infinite, Timeout.Infinite);

            // Kick off immediate initial refresh off the caller thread
            TriggerTokenRescan();
            TriggerQuotaRefresh(true);
        }

        public void RefreshNow()
        {
            if (_disposed != 0)
                return;
            TriggerTokenRescan();
            TriggerQuotaRefresh(true);
        }

        public void NotifyOverlayShown()
        {
            if (_disposed != 0)
                return;

            DateTime lastFetch;
            lock (_stateLock)
            {
                lastFetch = _latestQuota.FetchedUtc > _lastQuotaAttemptUtc
                    ? _latestQuota.FetchedUtc
                    : _lastQuotaAttemptUtc;
            }

            if (DateTime.UtcNow - lastFetch > OverlayShownThreshold)
                TriggerQuotaRefresh(false);
        }

        public void ApplySettings(AppSettings s)
        {
            if (_disposed != 0 || s == null)
                return;

            bool intervalChanged;
            bool rootsChanged;
            bool modeChanged;
            bool agyPathChanged;

            lock (_stateLock)
            {
                var old = _settings;
                var next = CloneSettings(s);

                intervalChanged = old.QuotaRefreshSeconds != next.QuotaRefreshSeconds;
                rootsChanged = !ListEquals(old.ExtraHistoryRoots, next.ExtraHistoryRoots);
                modeChanged = old.WeekMode != next.WeekMode;
                agyPathChanged = !string.Equals(old.AgyPath ?? "", next.AgyPath ?? "", StringComparison.Ordinal);

                _settings = next;
            }

            if (intervalChanged && _quotaTimer != null)
            {
                int quotaMs = GetQuotaIntervalMs();
                try { _quotaTimer.Change(quotaMs, quotaMs); } catch { }
            }

            if (rootsChanged && _started)
                RebuildWatchers();

            if (rootsChanged || modeChanged)
                TriggerTokenRescan();

            if (agyPathChanged)
                TriggerQuotaRefresh(true);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            try { _cts.Cancel(); } catch { }

            DisposeTimer(ref _quotaTimer);
            DisposeTimer(ref _tokenSafetyTimer);
            DisposeTimer(ref _tokenDebounceTimer);
            ClearWatchers();

            try { _cts.Dispose(); } catch { }
        }

        private int GetQuotaIntervalMs()
        {
            int seconds;
            lock (_stateLock)
                seconds = _settings.QuotaRefreshSeconds;
            if (seconds < 15) seconds = 15;
            if (seconds > 3600) seconds = 3600;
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

                        // If QuotaCycle reset time changed, recompute token window immediately
                        if (modeIsQuotaCycle && oldReset != newReset)
                            TriggerTokenRescan();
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

        private void TriggerTokenRescan()
        {
            if (_disposed != 0)
                return;

            if (Interlocked.CompareExchange(ref _tokenRunning, 1, 0) != 0)
            {
                Interlocked.Exchange(ref _tokenPending, 1);
                return;
            }

            PublishState();

            Task.Run(() =>
            {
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

                        lock (_stateLock)
                            _latestTokens = report;

                        PublishState();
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
                    if (_disposed == 0)
                        PublishState();
                }
            });
        }

        private void ScheduleDebouncedTokenRescan()
        {
            if (_disposed != 0)
                return;
            var timer = _tokenDebounceTimer;
            if (timer == null)
                return;
            try
            {
                timer.Change(TokenDebounceDelay, Timeout.InfiniteTimeSpan);
            }
            catch
            {
                // Ignore if disposed concurrently.
            }
        }

        public void SetUpdateInfo(UpdateInfo info)
        {
            if (_disposed != 0)
                return;
            lock (_stateLock)
                _latestUpdates = info ?? new UpdateInfo();
            PublishState();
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
                catch
                {
                    // Swallow subscriber exceptions to keep engine healthy.
                }
            }
        }

        private void RebuildWatchers()
        {
            List<string> extraRoots;
            lock (_stateLock)
                extraRoots = new List<string>(_settings.ExtraHistoryRoots);

            ClearWatchers();

            lock (_watcherLock)
            {
                if (_disposed != 0)
                    return;

                var dirs = HistoryLocator.GetWatchDirectories(_homeDir, extraRoots);
                for (int i = 0; i < dirs.Count; i++)
                {
                    try
                    {
                        var fsw = new FileSystemWatcher(dirs[i], "*.db*")
                        {
                            IncludeSubdirectories = false,
                            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
                            EnableRaisingEvents = true,
                        };
                        fsw.Changed += OnHistoryFileEvent;
                        fsw.Created += OnHistoryFileEvent;
                        fsw.Deleted += OnHistoryFileEvent;
                        fsw.Renamed += OnHistoryFileRenamed;
                        _watchers.Add(fsw);
                    }
                    catch
                    {
                        // Ignore unwatched directory errors.
                    }
                }

                string parentGemini = HistoryLocator.GetParentGeminiDir(_homeDir);
                if (parentGemini != null)
                {
                    try
                    {
                        _parentWatcher = new FileSystemWatcher(parentGemini)
                        {
                            IncludeSubdirectories = false,
                            NotifyFilter = NotifyFilters.DirectoryName,
                            EnableRaisingEvents = true,
                        };
                        _parentWatcher.Created += OnParentDirEvent;
                        _parentWatcher.Renamed += OnParentDirRenamed;
                    }
                    catch
                    {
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
        }

        private static void DisposeTimer(ref Timer timer)
        {
            var t = Interlocked.Exchange(ref timer, null);
            if (t != null)
            {
                try { t.Dispose(); } catch { }
            }
        }

        private static void SafeTimerCallback(Action action)
        {
            try
            {
                action();
            }
            catch
            {
                // Swallow exceptions inside timer callbacks.
            }
        }

        private static AppSettings CloneSettings(AppSettings s)
        {
            return new AppSettings
            {
                QuotaRefreshSeconds = s.QuotaRefreshSeconds,
                WeekMode = s.WeekMode,
                Hotkey = s.Hotkey,
                SwallowHotkey = s.SwallowHotkey,
                OverlayX = s.OverlayX,
                OverlayY = s.OverlayY,
                HasSavedPosition = s.HasSavedPosition,
                OverlayWidth = s.OverlayWidth,
                OpacityPercent = s.OpacityPercent,
                ScalePercent = s.ScalePercent,
                ClickThrough = s.ClickThrough,
                Minimized = s.Minimized,
                ShowOnStartup = s.ShowOnStartup,
                StartWithWindows = s.StartWithWindows,
                AutoCheckUpdates = s.AutoCheckUpdates,
                UpdateFeedUrl = s.UpdateFeedUrl ?? "",
                AgyPath = s.AgyPath ?? "",
                ExtraHistoryRoots = s.ExtraHistoryRoots != null ? new List<string>(s.ExtraHistoryRoots) : new List<string>(),
                ShowTokenBreakdown = s.ShowTokenBreakdown,
                Compact = s.Compact,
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
