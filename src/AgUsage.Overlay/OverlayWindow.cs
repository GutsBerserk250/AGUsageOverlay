using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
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
        private readonly int _showExistingMessage;
        private readonly Action _onShowExistingRequested;
        private readonly Timer _tickTimer;

        private UsageState _state = new UsageState();
        private Size _currentSize = new Size(368, 300);
        private Rectangle _headerRect;
        private Rectangle _minimizeRect;
        private Rectangle _closeRect;
        private Rectangle _updateBannerRect;
        private Rectangle _resizeGripRect;

        private OverlayHoverTarget _hover = OverlayHoverTarget.None;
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

        public OverlayWindow(
            AppSettings settings,
            int showExistingMessage,
            Action onShowExistingRequested,
            Action onLayoutCommitted,
            Action<Point> onContextMenuRequested,
            Action onToggleMinimize,
            Action onHideRequested,
            Action onUpdateBannerClicked)
        {
            _settings = settings ?? new AppSettings();
            _showExistingMessage = showExistingMessage;
            _onShowExistingRequested = onShowExistingRequested;
            _onLayoutCommitted = onLayoutCommitted;
            _onContextMenuRequested = onContextMenuRequested;
            _onToggleMinimize = onToggleMinimize;
            _onHideRequested = onHideRequested;
            _onUpdateBannerClicked = onUpdateBannerClicked;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Text = "AG Usage Overlay";
            DoubleBuffered = false;
            BackColor = Color.Black;
            Size = _currentSize;

            _tickTimer = new Timer { Interval = 1000 };
            _tickTimer.Tick += (_, __) =>
            {
                if (Visible && _resizing == ResizeEdge.None && !_dragging)
                {
                    RenderNow();
                }
            };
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
                if (_settings != null && _settings.ClickThrough)
                {
                    cp.ExStyle |= NativeMethods.WS_EX_TRANSPARENT;
                }
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            _dpiScale = NativeMethods.GetDpiScaleForWindow(Handle);
            ApplyClickThroughStyle(_settings.ClickThrough);
            EnsureInitialPosition();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_MOUSEACTIVATE)
            {
                m.Result = new IntPtr(NativeMethods.MA_NOACTIVATE);
                return;
            }

            if (_showExistingMessage != 0 && m.Msg == _showExistingMessage)
            {
                try { _onShowExistingRequested?.Invoke(); } catch { }
                m.Result = IntPtr.Zero;
                return;
            }

            if (m.Msg == NativeMethods.WM_DPICHANGED)
            {
                int newDpi = m.WParam.ToInt32() & 0xFFFF;
                if (newDpi >= 48 && newDpi <= 480)
                {
                    _dpiScale = newDpi / 96f;
                    _dirty = true;
                    if (Visible) RenderNow();
                }
            }

            if (m.Msg == NativeMethods.WM_DISPLAYCHANGE)
            {
                ClampAndMove(Location);
            }

            base.WndProc(ref m);
        }

        public void SetTopMostSuspended(bool suspended)
        {
            _topMostSuspended = suspended;
            if (!IsHandleCreated || IsDisposed) return;

            if (suspended)
            {
                // Drop overlay below topmost popups/menus/dialogs so right-click menu & dialogs are ALWAYS clickable above it.
                NativeMethods.SetWindowPos(
                    Handle,
                    NativeMethods.HWND_NOTOPMOST,
                    0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
            }
            else if (Visible)
            {
                ReassertTopMost();
            }
        }

        public void SetState(UsageState state)
        {
            _state = state ?? new UsageState();
            int desiredTick = (_state.Activity != null && _state.Activity.RunningCount > 0) ? 500 : 1000;
            if (_tickTimer.Interval != desiredTick)
                _tickTimer.Interval = desiredTick;
            _dirty = true;
            if (Visible)
            {
                RenderNow();
            }
        }

        public void ApplySettings()
        {
            if (IsHandleCreated)
            {
                ApplyClickThroughStyle(_settings.ClickThrough);
            }
            _dirty = true;
            if (Visible)
            {
                RenderNow();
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
            if (_dirty || !Visible)
            {
                RenderNow();
            }
            if (!Visible)
            {
                base.Show();
            }
            ReassertTopMost();
            _tickTimer.Start();
        }

        public void HideOverlay()
        {
            _tickTimer.Stop();
            CancelPointerOps();
            if (Visible)
            {
                base.Hide();
            }
        }

        public void ReassertTopMost()
        {
            if (!IsHandleCreated || _topMostSuspended) return;
            NativeMethods.SetWindowPos(
                Handle,
                NativeMethods.HWND_TOPMOST,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
        }

        private void CancelPointerOps()
        {
            if (_dragging || _resizing != ResizeEdge.None)
            {
                _dragging = false;
                _resizing = ResizeEdge.None;
                Capture = false;
            }
            if (_hover != OverlayHoverTarget.None)
            {
                _hover = OverlayHoverTarget.None;
            }
            Cursor = Cursors.Default;
        }

        private void ApplyClickThroughStyle(bool clickThrough)
        {
            if (!IsHandleCreated) return;
            long ex = NativeMethods.GetWindowLongPtr(Handle, NativeMethods.GWL_EXSTYLE).ToInt64();
            long target = clickThrough
                ? (ex | NativeMethods.WS_EX_TRANSPARENT)
                : (ex & ~NativeMethods.WS_EX_TRANSPARENT);
            if (target != ex)
            {
                NativeMethods.SetWindowLongPtr(Handle, NativeMethods.GWL_EXSTYLE, new IntPtr(target));
                NativeMethods.SetWindowPos(
                    Handle, IntPtr.Zero, 0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
            }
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

        private void RenderNow(Point? explicitLocation = null)
        {
            if (!IsHandleCreated || IsDisposed) return;

            OverlayRenderResult result = null;
            try
            {
                result = OverlayRenderer.RenderWithLayout(_state, _settings, DateTime.UtcNow, _dpiScale, _hover);
                var bmp = result.Bitmap;
                bool sizeChanged = _currentSize != bmp.Size;
                _currentSize = bmp.Size;
                _headerRect = result.HeaderRect;
                _minimizeRect = result.MinimizeRect;
                _closeRect = result.CloseRect;
                _updateBannerRect = result.UpdateBannerRect;
                _resizeGripRect = result.ResizeGripRect;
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

                PushLayeredBitmap(bmp, pos, _settings.OpacityPercent);
                ReassertTopMost();
            }
            finally
            {
                if (result != null && result.Bitmap != null)
                    result.Bitmap.Dispose();
            }
        }

        private void PushLayeredBitmap(Bitmap bitmap, Point screenLocation, int opacityPercent)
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

                int clampedOpacity = Math.Max(40, Math.Min(100, opacityPercent));
                byte alpha = (byte)Math.Round(clampedOpacity * 255.0 / 100.0);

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
            Point clamped = ClampToMonitor(desired, _currentSize);
            Location = clamped;
            if (IsHandleCreated && Visible)
            {
                NativeMethods.SetWindowPos(
                    Handle,
                    _topMostSuspended ? NativeMethods.HWND_NOTOPMOST : NativeMethods.HWND_TOPMOST,
                    clamped.X, clamped.Y, 0, 0,
                    NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
            }
        }

        private static Point ClampToMonitor(Point pt, Size sz)
        {
            var center = new Point(pt.X + sz.Width / 2, pt.Y + sz.Height / 2);
            var screen = Screen.FromPoint(center) ?? Screen.PrimaryScreen;
            var wa = screen != null ? screen.WorkingArea : new Rectangle(0, 0, 1920, 1080);

            int maxX = Math.Max(wa.Left, wa.Right - sz.Width);
            int maxY = Math.Max(wa.Top, wa.Bottom - sz.Height);
            int x = Math.Max(wa.Left, Math.Min(maxX, pt.X));
            int y = Math.Max(wa.Top, Math.Min(maxY, pt.Y));
            return new Point(x, y);
        }

        private ResizeEdge HitTestResizeEdge(Point clientPt)
        {
            if (_settings.ClickThrough) return ResizeEdge.None;

            int edge = Math.Max(7, (int)Math.Round(8 * _dpiScale));
            int corner = Math.Max(15, (int)Math.Round(18 * _dpiScale));
            int w = _currentSize.Width;
            int h = _currentSize.Height;

            if (!_settings.Minimized)
            {
                if (_resizeGripRect.Contains(clientPt) || (clientPt.X >= w - corner && clientPt.Y >= h - corner))
                    return ResizeEdge.BottomRight;
                if (clientPt.X <= corner && clientPt.Y >= h - corner)
                    return ResizeEdge.BottomLeft;
            }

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
            if (_settings.ClickThrough) return OverlayHoverTarget.None;
            if (_minimizeRect.Contains(clientPt)) return OverlayHoverTarget.Minimize;
            if (_closeRect.Contains(clientPt)) return OverlayHoverTarget.Close;
            if (!_settings.Minimized && !_updateBannerRect.IsEmpty && _updateBannerRect.Contains(clientPt))
                return OverlayHoverTarget.UpdateBanner;
            return OverlayHoverTarget.None;
        }

        private void UpdateHoverAndCursor(Point clientPt)
        {
            var newHover = HitTestControl(clientPt);
            if (newHover != _hover)
            {
                _hover = newHover;
                if (Visible) RenderNow();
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

            // Interactive buttons first
            var ctrl = HitTestControl(e.Location);
            if (ctrl == OverlayHoverTarget.Minimize)
            {
                _hover = OverlayHoverTarget.None;
                _onToggleMinimize?.Invoke();
                return;
            }
            if (ctrl == OverlayHoverTarget.Close)
            {
                _hover = OverlayHoverTarget.None;
                _onHideRequested?.Invoke();
                return;
            }
            if (ctrl == OverlayHoverTarget.UpdateBanner)
            {
                _hover = OverlayHoverTarget.None;
                _onUpdateBannerClicked?.Invoke();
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
                int nx = _dragStartLocation.X + (cur.X - _dragStartScreen.X);
                int ny = _dragStartLocation.Y + (cur.Y - _dragStartScreen.Y);
                ClampAndMove(new Point(nx, ny));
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
            int minPx = (int)Math.Round(OverlayRenderer.MinLogicalWidth * _dpiScale);
            int maxPx = (int)Math.Round(OverlayRenderer.MaxLogicalWidth * _dpiScale);
            targetPxW = Math.Max(minPx, Math.Min(maxPx, targetPxW));

            if (_resizing == ResizeEdge.BottomRight || _resizing == ResizeEdge.BottomLeft)
            {
                // Corner drag scales font + spacing + width proportionally
                int pct = (int)Math.Round((targetPxW / (OverlayRenderer.BaseWidth * _dpiScale)) * 100.0);
                pct = Math.Max(75, Math.Min(180, pct));
                _settings.ScalePercent = pct;
                _settings.OverlayWidth = 0;
            }
            else
            {
                // Side-edge drag adjusts width smoothly while keeping font scale crisp
                int logicalW = (int)Math.Round(targetPxW / _dpiScale);
                logicalW = Math.Max(OverlayRenderer.MinLogicalWidth, Math.Min(OverlayRenderer.MaxLogicalWidth, logicalW));
                _settings.OverlayWidth = logicalW;
            }

            Point? explicitPos = null;
            if (isLeft)
            {
                // Predict new width to keep right edge visually anchored
                int nextW = _settings.OverlayWidth > 0
                    ? (int)Math.Round(_settings.OverlayWidth * _dpiScale)
                    : (int)Math.Round(OverlayRenderer.BaseWidth * (_settings.ScalePercent / 100f) * _dpiScale);
                nextW = Math.Max(minPx, Math.Min(maxPx, nextW));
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
                return;
            }

            if (_dragging)
            {
                _dragging = false;
                Capture = false;
                _settings.OverlayX = Location.X;
                _settings.OverlayY = Location.Y;
                _settings.HasSavedPosition = true;
                _onLayoutCommitted?.Invoke();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!_dragging && _resizing == ResizeEdge.None)
            {
                Cursor = Cursors.Default;
                if (_hover != OverlayHoverTarget.None)
                {
                    _hover = OverlayHoverTarget.None;
                    if (Visible) RenderNow();
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _tickTimer.Stop();
                _tickTimer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
