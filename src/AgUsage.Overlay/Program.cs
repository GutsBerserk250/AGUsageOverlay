using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using AgUsage.Core;

namespace AgUsage.Overlay
{
    internal static class Program
    {
        private const string MutexName = @"Local\AGUsageOverlay_v1";
        private const string ShowMessageName = "AGUsageOverlay_ShowExisting_v1";

        [STAThread]
        private static int Main(string[] args)
        {
            RegisterGlobalExceptionHandlers();
            UpdateManager.EnsureTls12();
            NativeMethods.TryEnablePerMonitorDpiV2();

            // Parse CLI flags
            bool startInTray = false;
            string selftestDir = null;
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string a = args[i] ?? "";
                    if (string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase))
                    {
                        startInTray = true;
                    }
                    else if (string.Equals(a, "--selftest", StringComparison.OrdinalIgnoreCase))
                    {
                        if (i + 1 < args.Length)
                        {
                            selftestDir = args[i + 1];
                            i++;
                        }
                        else
                        {
                            selftestDir = Path.Combine(Path.GetTempPath(), "ag_usage_selftest");
                        }
                    }
                }
            }

            if (selftestDir != null)
            {
                try
                {
                    return SelfTest.Run(selftestDir);
                }
                catch (Exception ex)
                {
                    LogError("SelfTest", ex);
                    return 1;
                }
            }

            int showMsg = 0;
            try { showMsg = NativeMethods.RegisterWindowMessage(ShowMessageName); } catch { }

            bool createdNew = false;
            using (var mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    if (showMsg != 0)
                    {
                        NativeMethods.PostMessage(NativeMethods.HWND_BROADCAST, showMsg, IntPtr.Zero, IntPtr.Zero);
                    }
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                using (var ctx = new OverlayAppContext(startInTray, showMsg))
                {
                    Application.Run(ctx);
                }
            }

            return 0;
        }

        private static void RegisterGlobalExceptionHandlers()
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) => LogError("UIThread", e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                LogError("AppDomain", e.ExceptionObject as Exception ?? new Exception(Convert.ToString(e.ExceptionObject)));
            };
        }

        internal static void LogError(string source, Exception ex)
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "AGUsageOverlay");
                Directory.CreateDirectory(dir);
                string logPath = Path.Combine(dir, "error.log");
                string entry = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] "
                             + source + ": " + ex + Environment.NewLine + Environment.NewLine;
                File.AppendAllText(logPath, entry);
            }
            catch { }
        }
    }

    internal sealed class OverlayAppContext : ApplicationContext
    {
        private static readonly TimeSpan AutoUpdateInterval = TimeSpan.FromHours(6);

        private readonly AppSettings _settings;
        private readonly UsageEngine _engine;
        private readonly OverlayWindow _overlay;
        private readonly TrayController _tray;
        private readonly KeyboardHook _hook;
        private readonly System.Threading.Timer _updateTimer;
        private readonly CancellationTokenSource _updateCts = new CancellationTokenSource();

        private UpdateInfo _latestUpdates = new UpdateInfo();
        private int _updateCheckRunning;
        private bool _menuTopMostSuspended;
        private int _dialogTopMostSuspendCount;
        private bool _exiting;

        public OverlayAppContext(bool startInTray, int showExistingMessage)
        {
            _settings = SettingsStore.Load() ?? new AppSettings();
            ModelNames.EnsureDiskAliasesLoaded();
            AutoStart.Sync(_settings.StartWithWindows);

            _engine = new UsageEngine(_settings);

            _overlay = new OverlayWindow(
                _settings,
                showExistingMessage,
                onShowExistingRequested: () => ShowOverlay(),
                onLayoutCommitted: OnLayoutCommitted,
                onContextMenuRequested: pt => _tray.ShowContextMenuAt(pt),
                onToggleMinimize: ToggleMinimize,
                onHideRequested: HideOverlay,
                onUpdateBannerClicked: OpenUpdateDialog,
                isTopMostSuspensionAllowed: IsTopMostSuspensionAllowed,
                onClearCompletedClicked: ClearCompletedProjects,
                onDismissProjectClicked: DismissCompletedProject,
                onDismissUpdateBanner: DismissUpdateBanner,
                onToggleClickThroughRequested: ToggleClickThrough);

            _tray = new TrayController(
                _settings,
                isOverlayVisible: () => _overlay.Visible,
                onToggleOverlay: ToggleOverlay,
                onToggleMinimize: ToggleMinimize,
                onRefreshNow: () => _engine.RefreshNow(),
                onCheckUpdatesNow: () => CheckUpdatesAsync(showDialogWhenDone: true),
                onOpenUpdateDialog: OpenUpdateDialog,
                onInstallLocalUpdate: InstallLocalUpdate,
                onConfigureUpdateFeed: ConfigureUpdateFeed,
                onUpdateAgyCli: OpenUpdateAgyDialog,
                onMenuSuspendTopMost: SetMenuTopMostSuspended,
                onDialogSuspendTopMost: SetDialogTopMostSuspended,
                onResetLayout: ResetLayout,
                onSettingsChanged: OnSettingsChanged,
                onExit: ExitApp,
                onClearCompleted: ClearCompletedProjects,
                getCompletedCount: () => ProjectDismissalFilter.CountCompleted(_engine.Current != null ? _engine.Current.Activity : null),
                isClickThroughHotkeyRegistered: () => _overlay.IsClickThroughHotkeyRegistered);

            _hook = new KeyboardHook(_settings.Hotkey, _settings.SwallowHotkey, OnHotkeyPressed);
            _hook.Install();

            _engine.StateChanged += OnEngineStateChanged;
            _engine.DismissedProjectsChanged += OnDismissedProjectsChanged;

            // Ensure handle exists so RegisterWindowMessage broadcasts are received even while hidden
            var _ = _overlay.Handle;
            _tray.RefreshMenuChecks();

            _overlay.SetState(_engine.Current);
            _tray.UpdateTooltip(_engine.Current);

            if (!startInTray && _settings.ShowOnStartup)
            {
                ShowOverlay();
            }

            _engine.Start();

            // Delayed non-blocking auto-update check (4s after startup, then every 6h)
            _updateTimer = new System.Threading.Timer(_ =>
            {
                if (!_exiting && _settings.AutoCheckUpdates)
                {
                    CheckUpdatesAsync(showDialogWhenDone: false);
                }
            }, null, TimeSpan.FromSeconds(4), AutoUpdateInterval);
        }

        private bool IsTopMostSuspensionAllowed()
        {
            if (_dialogTopMostSuspendCount > 0)
                return true;
            if (_tray != null && _tray.IsMenuOpen)
                return true;
            // Self-heal stale menu flag if menu closed without firing expected sequence
            _menuTopMostSuspended = false;
            return false;
        }

        private void SetMenuTopMostSuspended(bool suspend)
        {
            if (_exiting || _overlay.IsDisposed) return;
            _menuTopMostSuspended = suspend;
            SyncTopMostSuspension();
        }

        private void SetDialogTopMostSuspended(bool suspend)
        {
            if (_exiting || _overlay.IsDisposed) return;
            if (suspend)
                _dialogTopMostSuspendCount++;
            else
                _dialogTopMostSuspendCount = Math.Max(0, _dialogTopMostSuspendCount - 1);
            SyncTopMostSuspension();
        }

        private void SyncTopMostSuspension()
        {
            bool suspend = _menuTopMostSuspended || _dialogTopMostSuspendCount > 0;
            _overlay.SetTopMostSuspended(suspend);
        }

        private void ResetLayout()
        {
            _settings.ScalePercent = 100;
            _settings.OverlayWidth = 0;
            _settings.HasSavedPosition = false;
            _settings.OverlayX = -1;
            _settings.OverlayY = -1;
            SettingsStore.Save(_settings);
            _overlay.ResetLayoutToDefault();
            _tray.RefreshMenuChecks();
        }

        private void RunWithDialog(Action dialogAction)
        {
            SetDialogTopMostSuspended(true);
            try
            {
                dialogAction();
            }
            finally
            {
                SetDialogTopMostSuspended(false);
            }
        }

        private void OnDismissedProjectsChanged()
        {
            if (_exiting || _overlay.IsDisposed || !_overlay.IsHandleCreated) return;
            try
            {
                _overlay.BeginInvoke((Action)(() =>
                {
                    if (_exiting || _overlay.IsDisposed) return;
                    _settings.DismissedCompletedProjects = _engine.GetDismissedProjectsSnapshot();
                    SettingsStore.Save(_settings);
                    _tray.RefreshMenuChecks();
                }));
            }
            catch { }
        }

        private void ClearCompletedProjects()
        {
            if (_exiting) return;
            int cleared = _engine.DismissAllCompleted();
            if (cleared > 0)
            {
                _settings.DismissedCompletedProjects = _engine.GetDismissedProjectsSnapshot();
                SettingsStore.Save(_settings);
            }
            _overlay.SetStateImmediate(_engine.Current);
            _tray.UpdateTooltip(_engine.Current);
            _tray.RefreshMenuChecks();
        }

        private void DismissCompletedProject(string sessionId)
        {
            if (_exiting || string.IsNullOrWhiteSpace(sessionId)) return;
            if (_engine.DismissProject(sessionId))
            {
                _settings.DismissedCompletedProjects = _engine.GetDismissedProjectsSnapshot();
                SettingsStore.Save(_settings);
            }
            _overlay.SetStateImmediate(_engine.Current);
            _tray.UpdateTooltip(_engine.Current);
            _tray.RefreshMenuChecks();
        }

        private void DismissUpdateBanner(UpdateBannerKind kind, string version)
        {
            if (_exiting) return;
            string normalized = UpdateBannerPolicy.NormalizeVersion(version);
            if (string.IsNullOrEmpty(normalized)) return;

            if (kind == UpdateBannerKind.Overlay)
            {
                _settings.DismissedOverlayUpdateVersion = normalized;
            }
            else if (kind == UpdateBannerKind.Agy)
            {
                _settings.DismissedAgyUpdateVersion = normalized;
            }
            else
            {
                return;
            }

            SettingsStore.Save(_settings);
            _overlay.SetStateImmediate(_engine.Current);
            _tray.RefreshMenuChecks();
        }

        private void OnEngineStateChanged(UsageState state)
        {
            if (_exiting || _overlay.IsDisposed || !_overlay.IsHandleCreated) return;
            try
            {
                _overlay.BeginInvoke((Action)(() =>
                {
                    if (_exiting || _overlay.IsDisposed) return;
                    _overlay.SetState(state);
                    _tray.UpdateTooltip(state);
                }));
            }
            catch { }
        }

        private void OnHotkeyPressed()
        {
            if (_exiting || _overlay.IsDisposed || !_overlay.IsHandleCreated) return;
            try
            {
                _overlay.BeginInvoke((Action)ToggleOverlay);
            }
            catch { }
        }

        private void ToggleOverlay()
        {
            if (_overlay.Visible)
                HideOverlay();
            else
                ShowOverlay();
        }

        private void ShowOverlay()
        {
            _overlay.ShowOverlay();
            _engine.NotifyOverlayShown();
            _tray.RefreshMenuChecks();
        }

        private void HideOverlay()
        {
            _overlay.HideOverlay();
            _tray.RefreshMenuChecks();
        }

        private void ToggleMinimize()
        {
            _settings.Minimized = !_settings.Minimized;
            SettingsStore.Save(_settings);
            if (!_overlay.Visible)
            {
                ShowOverlay();
            }
            else
            {
                _overlay.ApplySettings();
                _tray.RefreshMenuChecks();
            }
        }

        private void ToggleClickThrough()
        {
            if (_exiting || _overlay.IsDisposed) return;
            _settings.ClickThrough = !_settings.ClickThrough;
            _overlay.ApplySettings();
            _tray.RefreshMenuChecks();
        }

        private void OnLayoutCommitted()
        {
            SettingsStore.Save(_settings);
            _tray.RefreshMenuChecks();
        }

        private void OnSettingsChanged()
        {
            SettingsStore.Save(_settings);
            _hook.UpdateSettings(_settings.Hotkey, _settings.SwallowHotkey);
            _overlay.ApplySettings();
            _engine.ApplySettings(_settings);
            _tray.RefreshMenuChecks();
        }

        private void CheckUpdatesAsync(bool showDialogWhenDone)
        {
            if (_exiting) return;
            if (Interlocked.CompareExchange(ref _updateCheckRunning, 1, 0) != 0)
                return;

            string agyPath = _settings.AgyPath;
            string feedUrl = _settings.UpdateFeedUrl;

            Task.Run(async () =>
            {
                UpdateInfo info = null;
                try
                {
                    info = await UpdateManager.CheckForUpdatesAsync(
                        AppInfo.AppVersion,
                        agyPath,
                        feedUrl,
                        _updateCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    info = new UpdateInfo
                    {
                        CheckedUtc = DateTime.UtcNow,
                        Error = ex.Message,
                    };
                }
                finally
                {
                    Interlocked.Exchange(ref _updateCheckRunning, 0);
                }

                if (info == null || _exiting) return;
                _latestUpdates = info;
                _engine.SetUpdateInfo(info);

                if (showDialogWhenDone && !_overlay.IsDisposed && _overlay.IsHandleCreated)
                {
                    try
                    {
                        _overlay.BeginInvoke((Action)(() =>
                        {
                            if (!_exiting) OpenUpdateDialog();
                        }));
                    }
                    catch { }
                }
            });
        }

        private void OpenUpdateDialog()
        {
            if (_exiting) return;
            RunWithDialog(() =>
            {
                UpdateDialogs.ShowStatusDialog(
                    _latestUpdates,
                    _settings,
                    onRecheck: () => _latestUpdates,
                    onLaunchInstallerAndExit: LaunchInstallerAndExit,
                    onOpenConfigFeed: ConfigureUpdateFeed);
            });
        }

        private void InstallLocalUpdate()
        {
            if (_exiting) return;
            RunWithDialog(() => UpdateDialogs.PromptLocalInstallerUpdate(LaunchInstallerAndExit));
        }

        private void ConfigureUpdateFeed()
        {
            if (_exiting) return;
            string nextUrl = null;
            RunWithDialog(() =>
            {
                nextUrl = UpdateDialogs.PromptUpdateFeedUrl(_settings.UpdateFeedUrl);
            });

            if (nextUrl != null)
            {
                _settings.UpdateFeedUrl = nextUrl;
                SettingsStore.Save(_settings);
                _tray.RefreshMenuChecks();
                CheckUpdatesAsync(showDialogWhenDone: true);
            }
        }

        private void OpenUpdateAgyDialog()
        {
            if (_exiting) return;
            RunWithDialog(() => UpdateDialogs.ShowUpdateAgyDialog());
        }

        private void LaunchInstallerAndExit(string installerPath, bool silent)
        {
            try
            {
                UpdateManager.LaunchInstaller(installerPath, silent);
                ExitApp();
            }
            catch (Exception ex)
            {
                Program.LogError("UpdateLaunch", ex);
                RunWithDialog(() => MessageBox.Show(
                    "No se pudo iniciar el instalador:\n" + ex.Message,
                    "AG Usage Overlay",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error));
            }
        }

        private void ExitApp()
        {
            if (_exiting) return;
            _exiting = true;
            try { _updateCts.Cancel(); } catch { }
            try { _updateTimer.Dispose(); } catch { }
            try { _engine.StateChanged -= OnEngineStateChanged; } catch { }
            try { _engine.DismissedProjectsChanged -= OnDismissedProjectsChanged; } catch { }
            try { _hook.Dispose(); } catch { }
            try { _engine.Dispose(); } catch { }
            try { _overlay.HideOverlay(); _overlay.Dispose(); } catch { }
            try { _tray.Dispose(); } catch { }
            try { _updateCts.Dispose(); } catch { }
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_exiting)
            {
                ExitApp();
            }
            base.Dispose(disposing);
        }
    }
}
