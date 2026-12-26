using System;
using System.Drawing;
using System.IO;
using System.Threading;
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
                    // Signal existing instance to show the overlay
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
        private readonly AppSettings _settings;
        private readonly UsageEngine _engine;
        private readonly OverlayWindow _overlay;
        private readonly TrayController _tray;
        private readonly KeyboardHook _hook;
        private bool _exiting;

        public OverlayAppContext(bool startInTray, int showExistingMessage)
        {
            _settings = SettingsStore.Load() ?? new AppSettings();
            AutoStart.Sync(_settings.StartWithWindows);

            _engine = new UsageEngine(_settings);

            _overlay = new OverlayWindow(
                _settings,
                showExistingMessage,
                onShowExistingRequested: () => ShowOverlay(),
                onPositionCommitted: OnPositionCommitted,
                onContextMenuRequested: pt => _tray.ShowContextMenuAt(pt));

            _tray = new TrayController(
                _settings,
                isOverlayVisible: () => _overlay.Visible,
                onToggleOverlay: ToggleOverlay,
                onRefreshNow: () => _engine.RefreshNow(),
                onSettingsChanged: OnSettingsChanged,
                onExit: ExitApp);

            _hook = new KeyboardHook(_settings.Hotkey, _settings.SwallowHotkey, OnHotkeyPressed);
            _hook.Install();

            _engine.StateChanged += OnEngineStateChanged;

            // Ensure handle exists so RegisterWindowMessage broadcasts are received even while hidden
            var _ = _overlay.Handle;

            _overlay.SetState(_engine.Current);
            _tray.UpdateTooltip(_engine.Current);

            if (!startInTray && _settings.ShowOnStartup)
            {
                ShowOverlay();
            }

            _engine.Start();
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
            {
                _overlay.HideOverlay();
            }
            else
            {
                ShowOverlay();
            }
            _tray.RefreshMenuChecks();
        }

        private void ShowOverlay()
        {
            _overlay.ShowOverlay();
            _engine.NotifyOverlayShown();
            _tray.RefreshMenuChecks();
        }

        private void OnPositionCommitted(Point location)
        {
            _settings.OverlayX = location.X;
            _settings.OverlayY = location.Y;
            SettingsStore.Save(_settings);
        }

        private void OnSettingsChanged()
        {
            SettingsStore.Save(_settings);
            _hook.UpdateSettings(_settings.Hotkey, _settings.SwallowHotkey);
            _overlay.ApplySettings();
            _engine.ApplySettings(_settings);
            _tray.RefreshMenuChecks();
        }

        private void ExitApp()
        {
            if (_exiting) return;
            _exiting = true;
            try { _engine.StateChanged -= OnEngineStateChanged; } catch { }
            try { _hook.Dispose(); } catch { }
            try { _engine.Dispose(); } catch { }
            try { _overlay.HideOverlay(); _overlay.Dispose(); } catch { }
            try { _tray.Dispose(); } catch { }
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
