using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;
using AgUsage.Core;

namespace AgUsage.Overlay
{
    internal sealed class OverlayWindow : Form
    {
        private enum ResizeEdge
        {
            None = 0,
            Left,
            Right,
            BottomLeft,
            BottomRight,
        }

        private readonly AppSettings _settings;
        private readonly Action _onLayoutCommitted;
        private readonly Action<Point> _onContextMenuRequested;
        private readonly Action _onToggleMinimize;
        private readonly Action _onHideRequested;
        private readonly Action _onUpdateBannerClicked;
        private readonly Action<UpdateBannerKind, string> _onDismissUpdateBanner;
        private readonly Action _onToggleClickThroughRequested;
        private readonly Action _onClearCompletedClicked;
        private readonly Action<string> _onDismissProjectClicked;
        private readonly Func<bool> _isTopMostSuspensionAllowed;
        private readonly int _showExistingMessage;
        private readonly Action _onShowExistingRequested;
        private readonly Timer _tickTimer;
        private readonly Timer _animTimer;
        private readonly Timer _pendingRenderTimer;
        private readonly Timer _topMostWatchdog;
        private Timer _hoverPeekTimer;
        private readonly uint _ownPid;

        private const int NumericThrottleMs = 1000;
        private const int ClickThroughHotkeyId = 0x5454;

        private UsageState _state = new UsageState();
        private UsageState _renderedState = new UsageState();
        private string _lastCriticalSignature = "";
        private DateTime _lastRenderedStateUtc = DateTime.MinValue;
        private Size _currentSize = new Size(368, 300);
        private Rectangle _headerRect;
        private Rectangle _minimizeRect;
        private Rectangle _closeRect;
        private Rectangle _updateBannerRect;
        private Rectangle _updateBannerDismissRect;
        private Rectangle _resizeGripRect;
        private Rectangle _clearCompletedRect;
        private List<DismissProjectHit> _dismissProjectHits = new List<DismissProjectHit>();

        private OverlayHoverTarget _hover = OverlayHoverTarget.None;
        private string _hoveredDismissSessionId;
        private bool _hasPositioned;
        private bool _dragging;
        private ResizeEdge _resizing = ResizeEdge.None;
        private Point _dragStartScreen;
        private Point _dragStartLocation;
        private int _resizeStartWidth;
        private int _resizeStartScale;
        private int _resizeAnchorRight;
        private DateTime _lastResizeRenderUtc = DateTime.MinValue;
        private DateTime _lastHeaderClickUtc = DateTime.MinValue;
        private float _dpiScale = 1f;
        private bool _dirty = true;
        private bool _topMostSuspended;
        private readonly ClickThroughState _clickThroughState = new ClickThroughState();
        private bool _clickThroughHotkeyRegistered;
        private byte _currentAlpha;
        private bool _sessionEventsWired;
        private bool _timersDisposed;

        public event Action<bool> ClickThroughChanged;

        public bool IsClickThroughHotkeyRegistered => _clickThroughHotkeyRegistered;

        public OverlayWindow(
            AppSettings settings,
            int showExistingMessage,
            Action onShowExistingRequested,
            Action onLayoutCommitted,
            Action<Point> onContextMenuRequested,
            Action onToggleMinimize,
            Action onHideRequested,
            Action onUpdateBannerClicked,
            Func<bool> isTopMostSuspensionAllowed = null,
            Action onClearCompletedClicked = null,
            Action<string> onDismissProjectClicked = null,
            Action<UpdateBannerKind, string> onDismissUpdateBanner = null,
            Action onToggleClickThroughRequested = null)
        {
            _settings = settings ?? new AppSettings();
            _showExistingMessage = showExistingMessage;
            _onShowExistingRequested = onShowExistingRequested;
            _onLayoutCommitted = onLayoutCommitted;
            _onContextMenuRequested = onContextMenuRequested;
            _onToggleMinimize = onToggleMinimize;
            _onHideRequested = onHideRequested;
            _onUpdateBannerClicked = onUpdateBannerClicked;
            _onDismissUpdateBanner = onDismissUpdateBanner;
            _onToggleClickThroughRequested = onToggleClickThroughRequested;
            _onClearCompletedClicked = onClearCompletedClicked;
            _onDismissProjectClicked = onDismissProjectClicked;
            _isTopMostSuspensionAllowed = isTopMostSuspensionAllowed;
            _ownPid = unchecked((uint)Process.GetCurrentProcess().Id);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Text = "AG Usage Overlay";
            DoubleBuffered = false;
            BackColor = Color.Black;
            Size = _currentSize;

            _tickTimer = new Timer { Interval = 15000 };
            _tickTimer.Tick += (_, __) =>
            {
                if (Visible && _resizing == ResizeEdge.None && !_dragging && !_animTimer.Enabled)
                {
                    RenderNow(commitLatestState: true);
                }
                UpdateTickTimerInterval();
            };

            _animTimer = new Timer { Interval = MinimizedIndicator.AnimIntervalMs };
            _animTimer.Tick += (_, __) =>
            {
                if (!Visible || _dragging || _resizing != ResizeEdge.None || !HasRunningProjects())
                {
                    _animTimer.Stop();
                    return;
                }
                RenderNow(commitLatestState: false);
            };

            // Coalesces frequent numeric-only updates (~1000 ms max cadence) while keeping
            // critical state transitions (Running <-> Waiting <-> Completed) immediate.
            _pendingRenderTimer = new Timer { Interval = NumericThrottleMs };
            _pendingRenderTimer.Tick += (_, __) =>
            {
                _pendingRenderTimer.Stop();
                if (!Visible || _dragging || _resizing != ResizeEdge.None || IsDisposed)
                    return;
                RenderNow(commitLatestState: true);
            };

            // Dedicated Z-order watchdog: guarantees overlay stays above all normal/maximized apps
            // even after Win+D, Alt+Tab, screen unlock, fullscreen exit, or menu/dialog interactions.
            _topMostWatchdog = new Timer { Interval = 500 };
            _topMostWatchdog.Tick += (_, __) => EnsureTopMost(force: false);

            _currentAlpha = HoverToPeekPolicy.ComputeBaseAlphaByte(_settings.OpacityPercent);
            _hoverPeekTimer = new Timer { Interval = HoverToPeekPolicy.PollIntervalMs };
            _hoverPeekTimer.Tick += OnHoverPeekTick;

            try
            {
                SystemEvents.SessionSwitch += OnSessionSwitch;
                _sessionEventsWired = true;
            }
            catch { }
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_LAYERED
                            | NativeMethods.WS_EX_TOOLWINDOW
                            | NativeMethods.WS_EX_TOPMOST
                            | NativeMethods.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (e.Reason == SessionSwitchReason.SessionUnlock ||
                e.Reason == SessionSwitchReason.ConsoleConnect ||
                e.Reason == SessionSwitchReason.RemoteConnect)
            {
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (!IsDisposed && Visible)
                            EnsureTopMost(force: true);
                    }));
                }
                catch { }
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            _dpiScale = NativeMethods.GetDpiScaleForWindow(Handle);
            _clickThroughState.ResetOnStartup();
            ApplyClickThroughStyle(_clickThroughState.IsEnabled);
            RegisterClickThroughHotkey();
            EnsureInitialPosition();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            DisposeHoverPeekTimer();
            UnregisterClickThroughHotkey();
            base.OnHandleDestroyed(e);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (_timersDisposed || IsDisposed)
                return;
            UpdateHoverPeekTimer(restoreIfStopped: false);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_MOUSEACTIVATE)
            {
                m.Result = new IntPtr(NativeMethods.MA_NOACTIVATE);
                return;
            }

            if (m.Msg == NativeMethods.WM_WINDOWPOSCHANGING)
            {
                // Actively block any OS/other-app attempt to demote us out of TopMost while visible & unsuspended.
                if (Visible && !IsEffectivelySuspended() && m.LParam != IntPtr.Zero)
                {
                    try
                    {
                        var wp = (NativeMethods.WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(NativeMethods.WINDOWPOS));
                        if ((wp.flags & NativeMethods.SWP_NOZORDER) == 0 &&
                            wp.hwndInsertAfter != NativeMethods.HWND_TOPMOST)
                        {
                            wp.hwndInsertAfter = NativeMethods.HWND_TOPMOST;
                            Marshal.StructureToPtr(wp, m.LParam, false);
                        }
                    }
                    catch { }
                }
            }

            if (m.Msg == NativeMethods.WM_CAPTURECHANGED)
            {
                if (_dragging || _resizing != ResizeEdge.None)
                {
                    CommitOrCancelPointerOp();
                }
            }

            if (_showExistingMessage != 0 && m.Msg == _showExistingMessage)
            {
                try { _onShowExistingRequested?.Invoke(); } catch { }
                m.Result = IntPtr.Zero;
                return;
            }

            if (m.Msg == NativeMethods.WM_HOTKEY && m.WParam.ToInt64() == ClickThroughHotkeyId)
            {
                try { _onToggleClickThroughRequested?.Invoke(); } catch { }
                m.Result = IntPtr.Zero;
                return;
            }

            if (m.Msg == NativeMethods.WM_DPICHANGED)
            {
                int newDpi = m.WParam.ToInt32() & 0xFFFF;
                if (newDpi >= 48 && newDpi <= 480)
                {
                    _dpiScale = DpiScaleMath.ClampDpiScale(newDpi / 96f);
                    _dirty = true;
                    if (Visible)
                    {
                        RenderNow();
                        EnsureTopMost(force: true);
                    }
                }
            }

            if (m.Msg == NativeMethods.WM_DISPLAYCHANGE || m.Msg == NativeMethods.WM_SETTINGCHANGE)
            {
                ClampAndMove(Location);
                if (Visible) EnsureTopMost(force: true);
            }

            base.WndProc(ref m);
        }

        public void SetTopMostSuspended(bool suspended)
        {
            _topMostSuspended = suspended;
            if (!IsHandleCreated || IsDisposed) return;

            if (suspended)
            {
                // Temporarily step below topmost popups/menus/dialogs so right-click menu & dialogs are ALWAYS clickable above it.
                NativeMethods.SetWindowPos(
                    Handle,
                    NativeMethods.HWND_NOTOPMOST,
                    0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
            }
            else if (Visible)
            {
                EnsureTopMost(force: true);
            }
        }

        private bool IsEffectivelySuspended()
        {
            if (!_topMostSuspended)
                return false;

            // Self-healing safety net: if no menu or dialog is genuinely open anymore,
            // never allow TopMost to stay stuck suspended.
            if (_isTopMostSuspensionAllowed != null)
            {
                try
                {
                    if (!_isTopMostSuspensionAllowed())
                    {
                        _topMostSuspended = false;
                        return false;
                    }
                }
                catch { }
            }

            return true;
        }

        private bool HasRunningProjects()
        {
            return MinimizedIndicator.HasRunningProjects(_state);
        }

        private void UpdateAnimTimer()
        {
            bool shouldRun = MinimizedIndicator.ShouldAnimate(
                _state,
                Visible,
                _dragging || _resizing != ResizeEdge.None);
            if (shouldRun)
            {
                if (!_animTimer.Enabled)
                    _animTimer.Start();
            }
            else if (_animTimer.Enabled)
            {
                _animTimer.Stop();
            }
        }

        public void SetState(UsageState state)
        {
            _state = state ?? new UsageState();
            string criticalSig = BuildCriticalStateSignature(_state, _settings);
            bool criticalChanged = !string.Equals(criticalSig, _lastCriticalSignature, StringComparison.Ordinal);
            _lastCriticalSignature = criticalSig;
            _dirty = true;
            UpdateAnimTimer();

            if (!Visible || _dragging || _resizing != ResizeEdge.None)
                return;

            DateTime now = DateTime.UtcNow;
            double elapsedMs = _lastRenderedStateUtc == DateTime.MinValue
                ? double.MaxValue
                : (now - _lastRenderedStateUtc).TotalMilliseconds;

            if (criticalChanged || elapsedMs >= NumericThrottleMs)
            {
                RenderNow(commitLatestState: true);
            }
            else
            {
                int waitMs = Math.Max(50, (int)Math.Ceiling(NumericThrottleMs - elapsedMs));
                _pendingRenderTimer.Interval = waitMs;
                if (!_pendingRenderTimer.Enabled)
                    _pendingRenderTimer.Start();
            }
        }

        public void SetStateImmediate(UsageState state)
        {
            _state = state ?? new UsageState();
            _lastCriticalSignature = BuildCriticalStateSignature(_state, _settings);
            _dirty = true;
            UpdateAnimTimer();

            if (!Visible || _dragging || _resizing != ResizeEdge.None)
                return;

            RenderNow(commitLatestState: true);
        }

        private void UpdateTickTimerInterval()
        {
            if (_timersDisposed || _tickTimer == null)
                return;
            int target = NeedsSecondLevelRelativeTick(_renderedState ?? _state, DateTime.UtcNow) ? 1000 : 15000;
            if (_tickTimer.Interval != target)
                _tickTimer.Interval = target;
        }

        private bool NeedsSecondLevelRelativeTick(UsageState state, DateTime nowUtc)
        {
            if (state == null || _settings.Minimized || !Visible || _animTimer.Enabled)
                return false;

            if (!state.QuotaRefreshing && state.UpdatedUtc != default(DateTime))
            {
                double freshnessAge = (nowUtc - state.UpdatedUtc).TotalSeconds;
                if (freshnessAge >= 13.5 && freshnessAge < 60.0)
                    return true;
            }

            if (_settings.ShowProjectActivity && state.Activity != null && state.Activity.Projects != null)
            {
                int checkedCards = 0;
                for (int i = 0; i < state.Activity.Projects.Count && checkedCards < 2; i++)
                {
                    var p = state.Activity.Projects[i];
                    if (p == null) continue;
                    bool eligible = p.IsRunning
                                    || p.Status == ProjectActivityStatus.Waiting
                                    || p.Status == ProjectActivityStatus.Completed
                                    || p.Status == ProjectActivityStatus.Recent;
                    if (!eligible) continue;
                    checkedCards++;

                    bool showsRelative = (p.Status == ProjectActivityStatus.Completed && p.TotalSteps == 0)
                                         || p.Status == ProjectActivityStatus.Recent;
                    if (showsRelative && p.LastActivityUtc != default(DateTime))
                    {
                        double age = (nowUtc - p.LastActivityUtc).TotalSeconds;
                        if (age >= 0.0 && age < 60.0)
                            return true;
                    }
                }
            }

            return false;
        }

        private static string BuildCriticalStateSignature(UsageState state, AppSettings settings)
        {
            if (state == null)
                return "";

            var sb = new StringBuilder(128);
            sb.Append((int)MinimizedIndicator.ResolveState(state));
            sb.Append('|');
            sb.Append(state.Activity != null ? state.Activity.RunningCount : 0);
            sb.Append('|');
            sb.Append(ProjectDismissalFilter.CountCompleted(state.Activity));
            sb.Append('|');
            sb.Append(state.QuotaRefreshing ? '1' : '0');
            sb.Append('|');
            sb.Append(state.Quota != null ? (int)state.Quota.Status : 0);
            sb.Append('|');
            var banner = UpdateBannerPolicy.Evaluate(
                state.Updates,
                AppInfo.AppVersion,
                settings != null ? settings.DismissedOverlayUpdateVersion : "",
                settings != null ? settings.DismissedAgyUpdateVersion : "");
            if (banner.ShouldShow)
            {
                sb.Append((int)banner.Kind);
                sb.Append(':');
                sb.Append(banner.Version);
            }

            if (state.Activity != null && state.Activity.Projects != null)
            {
                int pLimit = Math.Min(4, state.Activity.Projects.Count);
                for (int i = 0; i < pLimit; i++)
                {
                    var p = state.Activity.Projects[i];
                    if (p == null) continue;
                    sb.Append(';');
                    sb.Append(p.SessionId ?? "");
                    sb.Append(':');
                    sb.Append((int)p.Status);
                    if (p.Agents != null)
                    {
                        int aLimit = Math.Min(6, p.Agents.Count);
                        for (int j = 0; j < aLimit; j++)
                        {
                            var a = p.Agents[j];
                            if (a == null) continue;
                            sb.Append(',');
                            sb.Append(a.SessionId ?? "");
                            sb.Append('=');
                            sb.Append((int)a.Status);
                        }
                    }
                }
            }

            return sb.ToString();
        }

        public void ApplySettings()
        {
            if (IsHandleCreated)
            {
                ApplyClickThroughStyle(_settings.ClickThrough);
            }
            UpdateHoverPeekTimer(restoreIfStopped: false);
            _dirty = true;
            if (Visible)
            {
                RenderNow();
                EnsureTopMost(force: true);
            }
        }

        public void ResetLayoutToDefault()
        {
            _hasPositioned = false;
            _dirty = true;
            if (IsHandleCreated)
            {
                EnsureInitialPosition();
                if (Visible)
                {
                    RenderNow(Location);
                    EnsureTopMost(force: true);
                }
            }
        }

        public void ShowOverlay()
        {
            if (!IsHandleCreated)
            {
                CreateControl();
            }
            _dpiScale = NativeMethods.GetDpiScaleForWindow(Handle);
            EnsureInitialPosition();
            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
            }
            if (_dirty || !Visible)
            {
                RenderNow();
            }
            if (!Visible)
            {
                base.Show();
            }
            EnsureTopMost(force: true);
            _tickTimer.Start();
            UpdateAnimTimer();
            _topMostWatchdog.Start();
            UpdateHoverPeekTimer(restoreIfStopped: false);
        }

        public void HideOverlay()
        {
            _pendingRenderTimer.Stop();
            _animTimer.Stop();
            _tickTimer.Stop();
            _topMostWatchdog.Stop();
            StopHoverPeekTimerAndRestore(renderIfChanged: false);
            CancelPointerOps();
            if (Visible)
            {
                base.Hide();
            }
        }

        public void ReassertTopMost()
        {
            EnsureTopMost(force: true);
        }

        public void EnsureTopMost(bool force)
        {
            if (!IsHandleCreated || IsDisposed || !Visible) return;
            if (IsEffectivelySuspended()) return;

            if (WindowState == FormWindowState.Minimized)
            {
                try { WindowState = FormWindowState.Normal; } catch { }
                force = true;
            }

            if (!force)
            {
                long ex = NativeMethods.GetWindowLongPtr(Handle, NativeMethods.GWL_EXSTYLE).ToInt64();
                bool hasTopMostStyle = (ex & NativeMethods.WS_EX_TOPMOST) != 0;
                if (hasTopMostStyle && !IsObscuredInZOrder())
                    return;
            }

            NativeMethods.SetWindowPos(
                Handle,
                NativeMethods.HWND_TOPMOST,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
        }

        private bool IsObscuredInZOrder()
        {
            NativeMethods.RECT myRect;
            if (!NativeMethods.GetWindowRect(Handle, out myRect))
                return true;

            var clsBuf = new StringBuilder(64);
            IntPtr cur = NativeMethods.GetWindow(Handle, NativeMethods.GW_HWNDPREV);
            int guard = 0;

            while (cur != IntPtr.Zero && guard++ < 48)
            {
                if (NativeMethods.IsWindowVisible(cur))
                {
                    uint pid;
                    NativeMethods.GetWindowThreadProcessId(cur, out pid);
                    if (pid != _ownPid)
                    {
                        NativeMethods.RECT r;
                        if (NativeMethods.GetWindowRect(cur, out r) && (r.Right - r.Left) > 0 && (r.Bottom - r.Top) > 0)
                        {
                            long otherEx = NativeMethods.GetWindowLongPtr(cur, NativeMethods.GWL_EXSTYLE).ToInt64();
                            bool otherIsTopMost = (otherEx & NativeMethods.WS_EX_TOPMOST) != 0;

                            // Any non-topmost visible window sitting above us means we lost TopMost band entirely.
                            if (!otherIsTopMost)
                                return true;

                            // If another topmost window overlaps our overlay rect, check if it's a normal app/overlay (not OS menu/tooltip/IME/taskbar).
                            bool intersects = r.Left < myRect.Right && r.Right > myRect.Left &&
                                              r.Top < myRect.Bottom && r.Bottom > myRect.Top;
                            if (intersects)
                            {
                                clsBuf.Clear();
                                NativeMethods.GetClassName(cur, clsBuf, clsBuf.Capacity);
                                string cls = clsBuf.ToString();
                                if (!IsTransientSystemClass(cls))
                                    return true;
                            }
                        }
                    }
                }

                cur = NativeMethods.GetWindow(cur, NativeMethods.GW_HWNDPREV);
            }

            return false;
        }

        private static bool IsTransientSystemClass(string cls)
        {
            if (string.IsNullOrEmpty(cls)) return false;
            return cls == "#32768"
                || cls == "tooltips_class32"
                || cls == "IME"
                || cls == "MSCTFIME UI"
                || cls == "Shell_TrayWnd"
                || cls == "Shell_SecondaryTrayWnd"
                || cls == "NotifyIconOverflowWindow"
                || cls == "TopLevelWindowForOverflowXamlIsland";
        }

        private void CancelPointerOps()
        {
            if (_dragging || _resizing != ResizeEdge.None)
            {
                _dragging = false;
                _resizing = ResizeEdge.None;
                Capture = false;
            }
            if (_hover != OverlayHoverTarget.None || _hoveredDismissSessionId != null)
            {
                _hover = OverlayHoverTarget.None;
                _hoveredDismissSessionId = null;
            }
            Cursor = Cursors.Default;
        }

        private void CommitOrCancelPointerOp()
        {
            bool wasActive = _dragging || _resizing != ResizeEdge.None;
            _dragging = false;
            _resizing = ResizeEdge.None;
            if (Capture) Capture = false;
            Cursor = Cursors.Default;
            if (wasActive)
            {
                if (_dirty && Visible)
                    RenderNow();
                _settings.OverlayX = Location.X;
                _settings.OverlayY = Location.Y;
                _settings.HasSavedPosition = true;
                _onLayoutCommitted?.Invoke();
                EnsureTopMost(force: true);
                UpdateAnimTimer();
            }
        }

        private void ApplyClickThroughStyle(bool clickThrough)
        {
            if (!IsHandleCreated) return;
            if (clickThrough && (_dragging || _resizing != ResizeEdge.None))
            {
                CommitOrCancelPointerOp();
            }

            long ex = NativeMethods.GetWindowLongPtr(Handle, NativeMethods.GWL_EXSTYLE).ToInt64();
            long target = ClickThroughPolicy.ApplyTransparentExStyle(ex, clickThrough);
            if (target != ex)
            {
                NativeMethods.SetWindowLongPtr(Handle, NativeMethods.GWL_EXSTYLE, new IntPtr(target));
                NativeMethods.SetWindowPos(
                    Handle,
                    IntPtr.Zero,
                    0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE
                        | NativeMethods.SWP_NOSIZE
                        | NativeMethods.SWP_NOZORDER
                        | NativeMethods.SWP_NOACTIVATE
                        | NativeMethods.SWP_FRAMECHANGED
                        | NativeMethods.SWP_NOOWNERZORDER);
                EnsureTopMost(force: true);
            }

            if (_clickThroughState.Set(clickThrough))
            {
                UpdateHoverPeekTimer(restoreIfStopped: false);
                try { ClickThroughChanged?.Invoke(clickThrough); } catch { }
            }
        }

        private bool IsHoverToPeekActive()
        {
            return !_timersDisposed
                && !IsDisposed
                && IsHandleCreated
                && Visible
                && _settings.HoverToPeek
                && _clickThroughState.IsEnabled;
        }

        private void UpdateHoverPeekTimer(bool restoreIfStopped)
        {
            if (_timersDisposed || IsDisposed || _hoverPeekTimer == null)
                return;

            if (IsHoverToPeekActive())
            {
                if (!_hoverPeekTimer.Enabled)
                    _hoverPeekTimer.Start();
            }
            else
            {
                StopHoverPeekTimerAndRestore(restoreIfStopped);
            }
        }

        private void StopHoverPeekTimerAndRestore(bool renderIfChanged)
        {
            if (_hoverPeekTimer != null && !_timersDisposed)
            {
                try { _hoverPeekTimer.Stop(); } catch { }
            }

            byte baseAlpha = HoverToPeekPolicy.ComputeBaseAlphaByte(_settings.OpacityPercent);
            bool changed = _currentAlpha != baseAlpha;
            _currentAlpha = baseAlpha;

            if (renderIfChanged && changed && Visible && IsHandleCreated && !IsDisposed)
            {
                RenderNow(commitLatestState: false);
            }
        }

        private void OnHoverPeekTick(object sender, EventArgs e)
        {
            if (_timersDisposed || _hoverPeekTimer == null || IsDisposed || !IsHandleCreated)
            {
                StopHoverPeekTimerAndRestore(renderIfChanged: false);
                return;
            }

            if (!IsHoverToPeekActive())
            {
                StopHoverPeekTimerAndRestore(renderIfChanged: Visible);
                return;
            }

            NativeMethods.RECT rect;
            if (!NativeMethods.GetWindowRect(Handle, out rect))
                return;

            Point cursor = Cursor.Position;
            bool isHovering = HoverToPeekPolicy.IsPointInsideRect(
                cursor.X,
                cursor.Y,
                rect.Left,
                rect.Top,
                rect.Right,
                rect.Bottom);
            byte targetAlpha = HoverToPeekPolicy.ComputeTargetAlphaByte(_settings.OpacityPercent, isHovering, true);
            byte nextAlpha = HoverToPeekPolicy.StepAlpha(_currentAlpha, targetAlpha);
            if (nextAlpha != _currentAlpha)
            {
                _currentAlpha = nextAlpha;
                RenderNow(commitLatestState: false);
            }
        }

        private void DisposeHoverPeekTimer()
        {
            var timer = _hoverPeekTimer;
            _hoverPeekTimer = null;
            if (timer != null)
            {
                try { timer.Tick -= OnHoverPeekTick; } catch { }
                DisposeTimerSafe(timer);
            }
        }

        private void RegisterClickThroughHotkey()
        {
            if (!IsHandleCreated || IsDisposed)
            {
                _clickThroughHotkeyRegistered = false;
                return;
            }
            if (_clickThroughHotkeyRegistered)
                return;

            try
            {
                _clickThroughHotkeyRegistered = NativeMethods.RegisterHotKey(
                    Handle,
                    ClickThroughHotkeyId,
                    NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT,
                    NativeMethods.VK_T);
            }
            catch
            {
                _clickThroughHotkeyRegistered = false;
            }
        }

        private void UnregisterClickThroughHotkey()
        {
            if (!_clickThroughHotkeyRegistered)
                return;

            _clickThroughHotkeyRegistered = false;
            try
            {
                if (IsHandleCreated)
                    NativeMethods.UnregisterHotKey(Handle, ClickThroughHotkeyId);
            }
            catch { }
        }

        private void EnsureInitialPosition()
        {
            if (_hasPositioned) return;
            _hasPositioned = true;

            if (_settings.HasSavedPosition)
            {
                Location = ClampToMonitor(new Point(_settings.OverlayX, _settings.OverlayY), _currentSize);
            }
            else
            {
                var wa = Screen.PrimaryScreen != null ? Screen.PrimaryScreen.WorkingArea : new Rectangle(0, 0, 1920, 1080);
                int margin = (int)Math.Round(24 * _dpiScale);
                Location = new Point(
                    Math.Max(wa.Left, wa.Right - _currentSize.Width - margin),
                    Math.Max(wa.Top, wa.Top + margin));
            }
        }

        private void RenderNow(Point? explicitLocation = null, bool commitLatestState = true)
        {
            if (!IsHandleCreated || IsDisposed) return;

            if (commitLatestState)
            {
                _pendingRenderTimer.Stop();
                _renderedState = _state;
                _lastRenderedStateUtc = DateTime.UtcNow;
            }

            OverlayRenderResult result = null;
            try
            {
                var stateToDraw = _renderedState ?? _state;
                result = OverlayRenderer.RenderWithLayout(stateToDraw, _settings, DateTime.UtcNow, _dpiScale, _hover, _hoveredDismissSessionId);
                var bmp = result.Bitmap;
                bool sizeChanged = _currentSize != bmp.Size;
                _currentSize = bmp.Size;
                _headerRect = result.HeaderRect;
                _minimizeRect = result.MinimizeRect;
                _closeRect = result.CloseRect;
                _updateBannerRect = result.UpdateBannerRect;
                _updateBannerDismissRect = result.UpdateBannerDismissRect;
                _resizeGripRect = result.ResizeGripRect;
                _clearCompletedRect = result.ClearCompletedRect;
                _dismissProjectHits = result.DismissProjectHits ?? new List<DismissProjectHit>();
                if (commitLatestState || ReferenceEquals(_renderedState, _state))
                    _dirty = false;

                Point pos = explicitLocation ?? Location;
                if (sizeChanged && !_settings.HasSavedPosition && !explicitLocation.HasValue)
                {
                    var wa = Screen.PrimaryScreen != null ? Screen.PrimaryScreen.WorkingArea : new Rectangle(0, 0, 1920, 1080);
                    int margin = (int)Math.Round(24 * _dpiScale);
                    pos = new Point(wa.Right - bmp.Width - margin, wa.Top + margin);
                }
                pos = ClampToMonitor(pos, bmp.Size);
                if (Location != pos)
                    Location = pos;

                byte alphaToPush = IsHoverToPeekActive()
                    ? _currentAlpha
                    : HoverToPeekPolicy.ComputeBaseAlphaByte(_settings.OpacityPercent);
                _currentAlpha = alphaToPush;
                PushLayeredBitmap(bmp, pos, alphaToPush);
                EnsureTopMost(force: false);
                UpdateTickTimerInterval();
            }
            finally
            {
                if (result != null && result.Bitmap != null)
                    result.Bitmap.Dispose();
            }
        }

        private void PushLayeredBitmap(Bitmap bitmap, Point screenLocation, byte alpha)
        {
            if (bitmap.PixelFormat != PixelFormat.Format32bppPArgb)
                throw new ArgumentException("Layered window bitmap must be Format32bppPArgb.");

            IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return;

            IntPtr memDc = IntPtr.Zero;
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;

            try
            {
                memDc = NativeMethods.CreateCompatibleDC(screenDc);
                if (memDc == IntPtr.Zero) return;

                hBitmap = bitmap.GetHbitmap(Color.FromArgb(0));
                oldBitmap = NativeMethods.SelectObject(memDc, hBitmap);

                var size = new NativeMethods.SIZE(bitmap.Width, bitmap.Height);
                var pointSource = new NativeMethods.POINT(0, 0);
                var topPos = new NativeMethods.POINT(screenLocation.X, screenLocation.Y);

                var blend = new NativeMethods.BLENDFUNCTION
                {
                    BlendOp = NativeMethods.AC_SRC_OVER,
                    BlendFlags = 0,
                    SourceConstantAlpha = alpha,
                    AlphaFormat = NativeMethods.AC_SRC_ALPHA
                };

                NativeMethods.UpdateLayeredWindow(
                    Handle,
                    screenDc,
                    ref topPos,
                    ref size,
                    memDc,
                    ref pointSource,
                    0,
                    ref blend,
                    NativeMethods.ULW_ALPHA);
            }
            finally
            {
                if (oldBitmap != IntPtr.Zero && memDc != IntPtr.Zero)
                    NativeMethods.SelectObject(memDc, oldBitmap);
                if (hBitmap != IntPtr.Zero)
                    NativeMethods.DeleteObject(hBitmap);
                if (memDc != IntPtr.Zero)
                    NativeMethods.DeleteDC(memDc);
                NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private void ClampAndMove(Point desired)
        {
            MoveTo(ClampToMonitor(desired, _currentSize));
        }

        private void MoveTo(Point target)
        {
            Location = target;
            if (IsHandleCreated && Visible)
            {
                NativeMethods.SetWindowPos(
                    Handle,
                    IsEffectivelySuspended() ? NativeMethods.HWND_NOTOPMOST : NativeMethods.HWND_TOPMOST,
                    target.X, target.Y, 0, 0,
                    NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
            }
        }

        private static RectI ToRectI(Rectangle r)
        {
            return new RectI(r.Left, r.Top, r.Right, r.Bottom);
        }

        private static RectI GetPrimaryWorkArea()
        {
            var primary = Screen.PrimaryScreen;
            var wa = primary != null ? primary.WorkingArea : new Rectangle(0, 0, 1920, 1080);
            return ToRectI(wa);
        }

        private static RectI[] GetMonitorWorkAreas()
        {
            var screens = Screen.AllScreens;
            if (screens == null || screens.Length == 0)
                return new[] { GetPrimaryWorkArea() };

            var areas = new RectI[screens.Length];
            for (int i = 0; i < screens.Length; i++)
            {
                areas[i] = screens[i] != null ? ToRectI(screens[i].WorkingArea) : GetPrimaryWorkArea();
            }
            return areas;
        }

        private static Point ClampToMonitor(Point pt, Size sz)
        {
            var primaryWa = GetPrimaryWorkArea();
            var areas = GetMonitorWorkAreas();
            var wa = WindowSnapMath.SelectMonitorWorkArea(pt.X, pt.Y, sz.Width, sz.Height, areas, primaryWa);
            var clamped = WindowSnapMath.ClampToWorkArea(pt.X, pt.Y, sz.Width, sz.Height, wa);
            return new Point(clamped.X, clamped.Y);
        }

        private ResizeEdge HitTestResizeEdge(Point clientPt)
        {
            if (_settings.ClickThrough || _settings.Minimized) return ResizeEdge.None;

            float eff = DpiScaleMath.EffectiveScale(_dpiScale, _settings.UiScale);
            int edge = Math.Max(7, DpiScaleMath.DipToPx(8f, eff));
            int corner = Math.Max(15, DpiScaleMath.DipToPx(18f, eff));
            int w = _currentSize.Width;
            int h = _currentSize.Height;

            if (_resizeGripRect.Contains(clientPt) || (clientPt.X >= w - corner && clientPt.Y >= h - corner))
                return ResizeEdge.BottomRight;
            if (clientPt.X <= corner && clientPt.Y >= h - corner)
                return ResizeEdge.BottomLeft;

            // Don't hijack header buttons on the top-right edge
            if (_minimizeRect.Contains(clientPt) || _closeRect.Contains(clientPt))
                return ResizeEdge.None;

            if (clientPt.X >= w - edge)
                return ResizeEdge.Right;
            if (clientPt.X <= edge)
                return ResizeEdge.Left;

            return ResizeEdge.None;
        }

        private OverlayHoverTarget HitTestControl(Point clientPt)
        {
            string unused;
            return HitTestControl(clientPt, out unused);
        }

        private OverlayHoverTarget HitTestControl(Point clientPt, out string dismissSessionId)
        {
            dismissSessionId = null;
            if (_settings.ClickThrough) return OverlayHoverTarget.None;
            if (_minimizeRect.Contains(clientPt)) return OverlayHoverTarget.Minimize;
            if (_closeRect.Contains(clientPt)) return OverlayHoverTarget.Close;
            if (!_settings.Minimized)
            {
                if (!_updateBannerDismissRect.IsEmpty && _updateBannerDismissRect.Contains(clientPt))
                    return OverlayHoverTarget.UpdateBannerDismiss;
                if (!_updateBannerRect.IsEmpty && _updateBannerRect.Contains(clientPt))
                    return OverlayHoverTarget.UpdateBanner;
                if (!_clearCompletedRect.IsEmpty && _clearCompletedRect.Contains(clientPt))
                    return OverlayHoverTarget.ClearCompleted;
                if (_dismissProjectHits != null)
                {
                    for (int i = 0; i < _dismissProjectHits.Count; i++)
                    {
                        var item = _dismissProjectHits[i];
                        if (item != null && !item.Rect.IsEmpty && item.Rect.Contains(clientPt))
                        {
                            dismissSessionId = item.SessionId;
                            return OverlayHoverTarget.DismissProject;
                        }
                    }
                }
            }
            return OverlayHoverTarget.None;
        }

        private void UpdateHoverAndCursor(Point clientPt)
        {
            string newDismissId;
            var newHover = HitTestControl(clientPt, out newDismissId);
            if (newHover != _hover || !string.Equals(newDismissId, _hoveredDismissSessionId, StringComparison.OrdinalIgnoreCase))
            {
                _hover = newHover;
                _hoveredDismissSessionId = newDismissId;
                if (Visible) RenderNow(commitLatestState: false);
            }

            if (newHover != OverlayHoverTarget.None)
            {
                Cursor = Cursors.Hand;
                return;
            }

            var edge = HitTestResizeEdge(clientPt);
            switch (edge)
            {
                case ResizeEdge.BottomRight: Cursor = Cursors.SizeNWSE; break;
                case ResizeEdge.BottomLeft: Cursor = Cursors.SizeNESW; break;
                case ResizeEdge.Left:
                case ResizeEdge.Right: Cursor = Cursors.SizeWE; break;
                default: Cursor = Cursors.Default; break;
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (_settings.ClickThrough) return;

            if (e.Button == MouseButtons.Right)
            {
                _onContextMenuRequested?.Invoke(Cursor.Position);
                return;
            }

            if (e.Button != MouseButtons.Left) return;

            // Interactive buttons first (before header double-click, resize, and drag)
            string dismissSessionId;
            var ctrl = HitTestControl(e.Location, out dismissSessionId);
            if (ctrl == OverlayHoverTarget.Minimize)
            {
                _hover = OverlayHoverTarget.None;
                _hoveredDismissSessionId = null;
                _onToggleMinimize?.Invoke();
                return;
            }
            if (ctrl == OverlayHoverTarget.Close)
            {
                _hover = OverlayHoverTarget.None;
                _hoveredDismissSessionId = null;
                _onHideRequested?.Invoke();
                return;
            }
            if (ctrl == OverlayHoverTarget.UpdateBannerDismiss)
            {
                _hover = OverlayHoverTarget.None;
                _hoveredDismissSessionId = null;
                var decision = UpdateBannerPolicy.Evaluate(
                    (_renderedState ?? _state)?.Updates,
                    AppInfo.AppVersion,
                    _settings.DismissedOverlayUpdateVersion,
                    _settings.DismissedAgyUpdateVersion);
                if (decision.ShouldShow)
                {
                    _onDismissUpdateBanner?.Invoke(decision.Kind, decision.Version);
                }
                return;
            }
            if (ctrl == OverlayHoverTarget.UpdateBanner)
            {
                _hover = OverlayHoverTarget.None;
                _hoveredDismissSessionId = null;
                _onUpdateBannerClicked?.Invoke();
                return;
            }
            if (ctrl == OverlayHoverTarget.ClearCompleted)
            {
                _hover = OverlayHoverTarget.None;
                _hoveredDismissSessionId = null;
                _onClearCompletedClicked?.Invoke();
                return;
            }
            if (ctrl == OverlayHoverTarget.DismissProject)
            {
                _hover = OverlayHoverTarget.None;
                _hoveredDismissSessionId = null;
                _onDismissProjectClicked?.Invoke(dismissSessionId);
                return;
            }

            // Double-click on header (or minimized pill body) toggles minimize/restore
            if (_headerRect.Contains(e.Location))
            {
                DateTime now = DateTime.UtcNow;
                if ((now - _lastHeaderClickUtc).TotalMilliseconds <= SystemInformation.DoubleClickTime)
                {
                    _lastHeaderClickUtc = DateTime.MinValue;
                    _onToggleMinimize?.Invoke();
                    return;
                }
                _lastHeaderClickUtc = now;
            }

            // Edge/corner resize
            var edge = HitTestResizeEdge(e.Location);
            if (edge != ResizeEdge.None)
            {
                _resizing = edge;
                _animTimer.Stop();
                _dragStartScreen = Cursor.Position;
                _dragStartLocation = Location;
                _resizeStartWidth = _currentSize.Width;
                _resizeStartScale = _settings.ScalePercent;
                _resizeAnchorRight = Location.X + _currentSize.Width;
                _lastResizeRenderUtc = DateTime.MinValue;
                Capture = true;
                return;
            }

            // Drag window
            _dragging = true;
            _animTimer.Stop();
            _dragStartScreen = Cursor.Position;
            _dragStartLocation = Location;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_settings.ClickThrough) return;

            if (_resizing != ResizeEdge.None)
            {
                HandleResizeMove();
                return;
            }

            if (_dragging)
            {
                Point cur = Cursor.Position;
                int rawX = _dragStartLocation.X + (cur.X - _dragStartScreen.X);
                int rawY = _dragStartLocation.Y + (cur.Y - _dragStartScreen.Y);
                var screen = Screen.FromPoint(cur) ?? Screen.PrimaryScreen;
                RectI wa = screen != null ? ToRectI(screen.WorkingArea) : GetPrimaryWorkArea();
                bool snapActive = _settings.SnapToEdge && (Control.ModifierKeys & Keys.Alt) == 0;
                PointI nextPos = snapActive
                    ? WindowSnapMath.SnapAndClamp(
                        rawX,
                        rawY,
                        _currentSize.Width,
                        _currentSize.Height,
                        wa,
                        true,
                        WindowSnapMath.GetSnapThresholdPx(_dpiScale))
                    : WindowSnapMath.ClampToWorkArea(rawX, rawY, _currentSize.Width, _currentSize.Height, wa);
                MoveTo(new Point(nextPos.X, nextPos.Y));
                return;
            }

            UpdateHoverAndCursor(e.Location);
        }

        private void HandleResizeMove()
        {
            DateTime now = DateTime.UtcNow;
            if ((now - _lastResizeRenderUtc).TotalMilliseconds < 25)
                return;
            _lastResizeRenderUtc = now;

            Point cur = Cursor.Position;
            int dx = cur.X - _dragStartScreen.X;
            bool isLeft = _resizing == ResizeEdge.Left || _resizing == ResizeEdge.BottomLeft;
            int signedDx = isLeft ? -dx : dx;

            int targetPxW = _resizeStartWidth + signedDx;
            float eff = DpiScaleMath.EffectiveScale(_dpiScale, _settings.UiScale);
            int minPx;
            int maxPx;
            DpiScaleMath.ComputeWidthBoundsPx(OverlayRenderer.MinLogicalWidth, OverlayRenderer.MaxLogicalWidth, _dpiScale, _settings.UiScale, out minPx, out maxPx);
            targetPxW = Math.Max(minPx, Math.Min(maxPx, targetPxW));

            if (_resizing == ResizeEdge.BottomRight || _resizing == ResizeEdge.BottomLeft)
            {
                // Corner drag scales font + spacing + width proportionally
                int pct = (int)Math.Round((targetPxW / (OverlayRenderer.BaseWidth * eff)) * 100.0);
                pct = Math.Max(75, Math.Min(180, pct));
                _settings.ScalePercent = pct;
                _settings.OverlayWidth = 0;
            }
            else
            {
                // Side-edge drag adjusts width smoothly while keeping font scale crisp
                int logicalW = DpiScaleMath.PxToDip(targetPxW, eff);
                logicalW = Math.Max(OverlayRenderer.MinLogicalWidth, Math.Min(OverlayRenderer.MaxLogicalWidth, logicalW));
                _settings.OverlayWidth = logicalW;
            }

            Point? explicitPos = null;
            if (isLeft)
            {
                // Predict new width to keep right edge visually anchored
                int nextW = DpiScaleMath.ComputeWindowWidthPx(
                    _settings.OverlayWidth,
                    OverlayRenderer.BaseWidth,
                    _settings.ScalePercent,
                    OverlayRenderer.MinLogicalWidth,
                    OverlayRenderer.MaxLogicalWidth,
                    _dpiScale,
                    _settings.UiScale);
                explicitPos = new Point(_resizeAnchorRight - nextW, _dragStartLocation.Y);
            }

            RenderNow(explicitPos);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;

            if (_resizing != ResizeEdge.None)
            {
                bool wasLeft = _resizing == ResizeEdge.Left || _resizing == ResizeEdge.BottomLeft;
                _resizing = ResizeEdge.None;
                Capture = false;

                Point? explicitPos = wasLeft
                    ? new Point(_resizeAnchorRight - _currentSize.Width, Location.Y)
                    : (Point?)null;
                RenderNow(explicitPos);

                _settings.OverlayX = Location.X;
                _settings.OverlayY = Location.Y;
                _settings.HasSavedPosition = true;
                _onLayoutCommitted?.Invoke();
                EnsureTopMost(force: true);
                UpdateAnimTimer();
                return;
            }

            if (_dragging)
            {
                _dragging = false;
                Capture = false;
                if (_dirty && Visible)
                    RenderNow();
                _settings.OverlayX = Location.X;
                _settings.OverlayY = Location.Y;
                _settings.HasSavedPosition = true;
                _onLayoutCommitted?.Invoke();
                EnsureTopMost(force: true);
                UpdateAnimTimer();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!_dragging && _resizing == ResizeEdge.None)
            {
                Cursor = Cursors.Default;
                if (_hover != OverlayHoverTarget.None || _hoveredDismissSessionId != null)
                {
                    _hover = OverlayHoverTarget.None;
                    _hoveredDismissSessionId = null;
                    if (Visible) RenderNow(commitLatestState: false);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                UnregisterClickThroughHotkey();
                if (_sessionEventsWired)
                {
                    try { SystemEvents.SessionSwitch -= OnSessionSwitch; } catch { }
                    _sessionEventsWired = false;
                }
                if (!_timersDisposed)
                {
                    _timersDisposed = true;
                    DisposeHoverPeekTimer();
                    DisposeTimerSafe(_topMostWatchdog);
                    DisposeTimerSafe(_pendingRenderTimer);
                    DisposeTimerSafe(_animTimer);
                    DisposeTimerSafe(_tickTimer);
                }
            }
            base.Dispose(disposing);
        }

        private static void DisposeTimerSafe(Timer timer)
        {
            if (timer == null)
                return;
            try { timer.Stop(); } catch { }
            try { timer.Dispose(); } catch { }
        }
    }
}
