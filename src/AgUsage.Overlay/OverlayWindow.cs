using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using AgUsage.Core;

namespace AgUsage.Overlay
{
    internal sealed class OverlayWindow : Form
    {
        private readonly AppSettings _settings;
        private readonly Action<Point> _onPositionCommitted;
        private readonly Action<Point> _onContextMenuRequested;
        private readonly int _showExistingMessage;
        private readonly Action _onShowExistingRequested;
        private readonly Timer _tickTimer;

        private UsageState _state = new UsageState();
        private Size _currentSize = new Size(368, 300);
        private bool _hasPositioned;
        private bool _dragging;
        private Point _dragStartScreen;
        private Point _dragStartLocation;
        private float _dpiScale = 1f;
        private bool _dirty = true;

        public OverlayWindow(
            AppSettings settings,
            int showExistingMessage,
            Action onShowExistingRequested,
            Action<Point> onPositionCommitted,
            Action<Point> onContextMenuRequested)
        {
            _settings = settings ?? new AppSettings();
            _showExistingMessage = showExistingMessage;
            _onShowExistingRequested = onShowExistingRequested;
            _onPositionCommitted = onPositionCommitted;
            _onContextMenuRequested = onContextMenuRequested;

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
                if (Visible)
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

        public void SetState(UsageState state)
        {
            _state = state ?? new UsageState();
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
            if (_dragging)
            {
                _dragging = false;
                Capture = false;
            }
            if (Visible)
            {
                base.Hide();
            }
        }

        public void ReassertTopMost()
        {
            if (!IsHandleCreated) return;
            NativeMethods.SetWindowPos(
                Handle,
                NativeMethods.HWND_TOPMOST,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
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

            if (_settings.OverlayX >= 0 && _settings.OverlayY >= 0)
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

        private void RenderNow()
        {
            if (!IsHandleCreated || IsDisposed) return;

            Bitmap bmp = null;
            try
            {
                bmp = OverlayRenderer.Render(_state, _settings, DateTime.UtcNow, _dpiScale);
                bool firstTimeSize = _currentSize != bmp.Size;
                _currentSize = bmp.Size;
                _dirty = false;

                Point pos = Location;
                if (firstTimeSize && _settings.OverlayX < 0 && _settings.OverlayY < 0)
                {
                    var wa = Screen.PrimaryScreen != null ? Screen.PrimaryScreen.WorkingArea : new Rectangle(0, 0, 1920, 1080);
                    int margin = (int)Math.Round(24 * _dpiScale);
                    pos = new Point(wa.Right - bmp.Width - margin, wa.Top + margin);
                }
                pos = ClampToMonitor(pos, bmp.Size);
                Location = pos;

                PushLayeredBitmap(bmp, pos, _settings.OpacityPercent);
                ReassertTopMost();
            }
            finally
            {
                if (bmp != null) bmp.Dispose();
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
                    NativeMethods.HWND_TOPMOST,
                    clamped.X, clamped.Y, 0, 0,
                    NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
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

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (_settings.ClickThrough) return;

            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                _dragStartScreen = Cursor.Position;
                _dragStartLocation = Location;
                Capture = true;
            }
            else if (e.Button == MouseButtons.Right)
            {
                _onContextMenuRequested?.Invoke(Cursor.Position);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_dragging) return;

            Point cur = Cursor.Position;
            int nx = _dragStartLocation.X + (cur.X - _dragStartScreen.X);
            int ny = _dragStartLocation.Y + (cur.Y - _dragStartScreen.Y);
            ClampAndMove(new Point(nx, ny));
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragging && e.Button == MouseButtons.Left)
            {
                _dragging = false;
                Capture = false;
                _onPositionCommitted?.Invoke(Location);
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
