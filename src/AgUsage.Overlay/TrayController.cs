using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using AgUsage.Core;

namespace AgUsage.Overlay
{
    internal sealed class TrayController : IDisposable
    {
        private readonly NotifyIcon _notifyIcon;
        private readonly ContextMenuStrip _menu;
        private readonly Icon _icon;
        private readonly AppSettings _settings;
        private readonly Action _onToggleOverlay;
        private readonly Func<bool> _isOverlayVisible;
        private readonly Action _onRefreshNow;
        private readonly Action _onSettingsChanged;
        private readonly Action _onExit;

        private ToolStripMenuItem _toggleItem;
        private ToolStripMenuItem _swallowItem;
        private ToolStripMenuItem _clickThroughItem;
        private ToolStripMenuItem _breakdownItem;
        private ToolStripMenuItem _compactItem;
        private ToolStripMenuItem _autoStartItem;
        private ToolStripMenuItem _intervalMenu;
        private ToolStripMenuItem _weekMenu;
        private ToolStripMenuItem _hotkeyMenu;
        private ToolStripMenuItem _opacityMenu;
        private ToolStripMenuItem _scaleMenu;
        private ToolStripMenuItem _agyPathItem;

        public TrayController(
            AppSettings settings,
            Func<bool> isOverlayVisible,
            Action onToggleOverlay,
            Action onRefreshNow,
            Action onSettingsChanged,
            Action onExit)
        {
            _settings = settings ?? new AppSettings();
            _isOverlayVisible = isOverlayVisible;
            _onToggleOverlay = onToggleOverlay;
            _onRefreshNow = onRefreshNow;
            _onSettingsChanged = onSettingsChanged;
            _onExit = onExit;

            _icon = LoadEmbeddedIcon();
            _menu = BuildMenu();

            _notifyIcon = new NotifyIcon
            {
                Icon = _icon,
                ContextMenuStrip = _menu,
                Text = "Antigravity Usage Overlay",
                Visible = true
            };
            _notifyIcon.DoubleClick += (_, __) => _onToggleOverlay?.Invoke();

            RefreshMenuChecks();
        }

        public ContextMenuStrip ContextMenu => _menu;

        public void ShowContextMenuAt(Point screenPoint)
        {
            RefreshMenuChecks();
            try
            {
                // Ensure the menu dismisses cleanly when clicking outside it.
                if (_menu.IsHandleCreated)
                {
                    NativeMethods.SetForegroundWindow(_menu.Handle);
                }
            }
            catch { }
            _menu.Show(screenPoint);
        }

        public void UpdateTooltip(UsageState state)
        {
            string tip = BuildCompactTooltip(state);
            if (tip.Length > 63) tip = tip.Substring(0, 63);
            try { _notifyIcon.Text = tip; } catch { }
        }

        private static string BuildCompactTooltip(UsageState state)
        {
            if (state == null) return "AG Usage Overlay";

            string parts = "AG Usage";
            if (state.Quota != null && state.Quota.Status == QuotaStatus.Ok && state.Quota.Groups.Count > 0)
            {
                foreach (var g in state.Quota.Groups)
                {
                    QuotaBucket wk = null;
                    foreach (var b in g.Buckets)
                    {
                        if (b.IsWeekly && b.RemainingFraction.HasValue) { wk = b; break; }
                    }
                    if (wk != null)
                    {
                        string tag = g.Family == ModelFamily.Gemini ? "G"
                                   : g.Family == ModelFamily.Claude ? "C"
                                   : g.Family == ModelFamily.Gpt ? "O" : "?";
                        int remPct = (int)Math.Round(Math.Max(0, Math.Min(1, wk.RemainingFraction.Value)) * 100);
                        parts += " · " + tag + ":" + remPct + "%";
                    }
                }
            }
            else if (state.Quota != null && state.Quota.Status == QuotaStatus.CliNotInstalled)
            {
                parts += " · sin agy";
            }
            else if (state.Quota != null && state.Quota.Status == QuotaStatus.NotSignedIn)
            {
                parts += " · sin sesión";
            }

            if (state.Tokens != null && state.Tokens.TotalTokens > 0)
            {
                parts += " · " + Fmt.Tokens(state.Tokens.TotalTokens);
            }

            return parts.Length > 63 ? parts.Substring(0, 63) : parts;
        }

        public void RefreshMenuChecks()
        {
            bool visible = _isOverlayVisible != null && _isOverlayVisible();
            string hk = OverlayRenderer.HotkeyDisplayLabel(_settings.Hotkey);
            _toggleItem.Text = (visible ? "Ocultar" : "Mostrar") + " (" + hk + ")";

            _swallowItem.Checked = _settings.SwallowHotkey;
            _clickThroughItem.Checked = _settings.ClickThrough;
            _breakdownItem.Checked = _settings.ShowTokenBreakdown;
            _compactItem.Checked = _settings.Compact;
            _autoStartItem.Checked = _settings.StartWithWindows;

            foreach (ToolStripMenuItem item in _intervalMenu.DropDownItems)
                item.Checked = Equals(item.Tag, _settings.QuotaRefreshSeconds);

            foreach (ToolStripMenuItem item in _weekMenu.DropDownItems)
                item.Checked = Equals(item.Tag, _settings.WeekMode);

            foreach (ToolStripMenuItem item in _hotkeyMenu.DropDownItems)
                item.Checked = Equals(item.Tag, _settings.Hotkey);

            foreach (ToolStripMenuItem item in _opacityMenu.DropDownItems)
                item.Checked = Equals(item.Tag, _settings.OpacityPercent);

            foreach (ToolStripMenuItem item in _scaleMenu.DropDownItems)
                item.Checked = Equals(item.Tag, _settings.ScalePercent);

            _agyPathItem.Text = string.IsNullOrWhiteSpace(_settings.AgyPath)
                ? "Ruta de agy… (auto)"
                : "Ruta de agy… (" + Path.GetFileName(_settings.AgyPath) + ")";
        }

        private ContextMenuStrip BuildMenu()
        {
            var menu = new ContextMenuStrip
            {
                Renderer = new DarkMenuRenderer(),
                ShowImageMargin = true,
                ShowCheckMargin = false,
                BackColor = DarkColorTable.MenuBg,
                ForeColor = DarkColorTable.MenuText,
                Font = ResolveMenuFont()
            };
            menu.Opening += (_, __) => RefreshMenuChecks();

            _toggleItem = new ToolStripMenuItem("Mostrar / Ocultar (+)", null, (_, __) => _onToggleOverlay?.Invoke())
            {
                Font = new Font(menu.Font, FontStyle.Bold)
            };
            menu.Items.Add(_toggleItem);
            menu.Items.Add(new ToolStripMenuItem("Actualizar ahora", null, (_, __) => _onRefreshNow?.Invoke()));
            menu.Items.Add(new ToolStripSeparator());

            // Intervalo de cuota
            _intervalMenu = new ToolStripMenuItem("Intervalo de cuota");
            AddIntervalItem(_intervalMenu, "30 s", 30);
            AddIntervalItem(_intervalMenu, "1 min", 60);
            AddIntervalItem(_intervalMenu, "2 min", 120);
            AddIntervalItem(_intervalMenu, "5 min", 300);
            menu.Items.Add(_intervalMenu);

            // Semana
            _weekMenu = new ToolStripMenuItem("Semana");
            AddWeekItem(_weekMenu, "Ciclo de cuota", WeekMode.QuotaCycle);
            AddWeekItem(_weekMenu, "Últimos 7 días", WeekMode.Rolling7Days);
            AddWeekItem(_weekMenu, "Desde el lunes", WeekMode.CalendarWeekMonday);
            menu.Items.Add(_weekMenu);

            // Tecla
            _hotkeyMenu = new ToolStripMenuItem("Tecla");
            AddHotkeyItem(_hotkeyMenu, "+ cualquiera", HotkeyMode.PlusAny);
            AddHotkeyItem(_hotkeyMenu, "+ numérico", HotkeyMode.NumpadPlus);
            AddHotkeyItem(_hotkeyMenu, "Ctrl + +", HotkeyMode.CtrlPlus);
            AddHotkeyItem(_hotkeyMenu, "Alt + +", HotkeyMode.AltPlus);
            menu.Items.Add(_hotkeyMenu);

            _swallowItem = new ToolStripMenuItem("Consumir tecla", null, (_, __) =>
            {
                _settings.SwallowHotkey = !_settings.SwallowHotkey;
                NotifyChanged();
            });
            menu.Items.Add(_swallowItem);

            menu.Items.Add(new ToolStripSeparator());

            // Opacidad
            _opacityMenu = new ToolStripMenuItem("Opacidad");
            foreach (int op in new[] { 100, 90, 80, 70, 60 })
            {
                int val = op;
                var it = new ToolStripMenuItem(val + " %", null, (_, __) =>
                {
                    _settings.OpacityPercent = val;
                    NotifyChanged();
                }) { Tag = val };
                _opacityMenu.DropDownItems.Add(it);
            }
            menu.Items.Add(_opacityMenu);

            // Tamaño
            _scaleMenu = new ToolStripMenuItem("Tamaño");
            foreach (int sc in new[] { 90, 100, 115, 130 })
            {
                int val = sc;
                var it = new ToolStripMenuItem(val + " %", null, (_, __) =>
                {
                    _settings.ScalePercent = val;
                    NotifyChanged();
                }) { Tag = val };
                _scaleMenu.DropDownItems.Add(it);
            }
            menu.Items.Add(_scaleMenu);

            _clickThroughItem = new ToolStripMenuItem("Atravesar clics", null, (_, __) =>
            {
                _settings.ClickThrough = !_settings.ClickThrough;
                NotifyChanged();
            });
            menu.Items.Add(_clickThroughItem);

            _breakdownItem = new ToolStripMenuItem("Mostrar desglose", null, (_, __) =>
            {
                _settings.ShowTokenBreakdown = !_settings.ShowTokenBreakdown;
                NotifyChanged();
            });
            menu.Items.Add(_breakdownItem);

            _compactItem = new ToolStripMenuItem("Modo compacto", null, (_, __) =>
            {
                _settings.Compact = !_settings.Compact;
                NotifyChanged();
            });
            menu.Items.Add(_compactItem);

            menu.Items.Add(new ToolStripSeparator());

            _autoStartItem = new ToolStripMenuItem("Iniciar con Windows", null, (_, __) =>
            {
                _settings.StartWithWindows = !_settings.StartWithWindows;
                AutoStart.Sync(_settings.StartWithWindows);
                NotifyChanged();
            });
            menu.Items.Add(_autoStartItem);

            _agyPathItem = new ToolStripMenuItem("Ruta de agy…", null, (_, __) => PromptAgyPath());
            menu.Items.Add(_agyPathItem);

            menu.Items.Add(new ToolStripMenuItem("Abrir carpeta de datos", null, (_, __) => OpenDataDir()));

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Salir", null, (_, __) => _onExit?.Invoke()));

            return menu;
        }

        private void AddIntervalItem(ToolStripMenuItem parent, string label, int seconds)
        {
            parent.DropDownItems.Add(new ToolStripMenuItem(label, null, (_, __) =>
            {
                _settings.QuotaRefreshSeconds = seconds;
                NotifyChanged();
            }) { Tag = seconds });
        }

        private void AddWeekItem(ToolStripMenuItem parent, string label, WeekMode mode)
        {
            parent.DropDownItems.Add(new ToolStripMenuItem(label, null, (_, __) =>
            {
                _settings.WeekMode = mode;
                NotifyChanged();
            }) { Tag = mode });
        }

        private void AddHotkeyItem(ToolStripMenuItem parent, string label, HotkeyMode mode)
        {
            parent.DropDownItems.Add(new ToolStripMenuItem(label, null, (_, __) =>
            {
                _settings.Hotkey = mode;
                NotifyChanged();
            }) { Tag = mode });
        }

        private void PromptAgyPath()
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "Seleccionar ejecutable agy (Antigravity CLI)";
                dlg.Filter = "Antigravity CLI (agy.exe;agy.cmd)|agy.exe;agy.cmd|Ejecutables (*.exe;*.cmd)|*.exe;*.cmd|Todos los archivos (*.*)|*.*";
                dlg.CheckFileExists = true;
                if (!string.IsNullOrWhiteSpace(_settings.AgyPath))
                {
                    try
                    {
                        string dir = Path.GetDirectoryName(_settings.AgyPath);
                        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                            dlg.InitialDirectory = dir;
                    }
                    catch { }
                }

                if (dlg.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.FileName))
                {
                    _settings.AgyPath = dlg.FileName;
                    NotifyChanged();
                    _onRefreshNow?.Invoke();
                }
                else if (!string.IsNullOrWhiteSpace(_settings.AgyPath))
                {
                    var res = MessageBox.Show(
                        "¿Deseas volver a la detección automática de agy?",
                        "AG Usage Overlay",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question);
                    if (res == DialogResult.Yes)
                    {
                        _settings.AgyPath = "";
                        NotifyChanged();
                        _onRefreshNow?.Invoke();
                    }
                }
            }
        }

        private static void OpenDataDir()
        {
            try
            {
                string dir = SettingsStore.Dir;
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = dir,
                        UseShellExecute = true
                    });
                }
            }
            catch { }
        }

        private void NotifyChanged()
        {
            RefreshMenuChecks();
            _onSettingsChanged?.Invoke();
        }

        private static Icon LoadEmbeddedIcon()
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                using (var stream = asm.GetManifestResourceStream("AgUsage.Overlay.app.ico"))
                {
                    if (stream != null)
                        return new Icon(stream);
                }
            }
            catch { }

            try
            {
                var exeIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (exeIcon != null) return exeIcon;
            }
            catch { }

            return (Icon)SystemIcons.Application.Clone();
        }

        private static Font ResolveMenuFont()
        {
            try { return new Font("Segoe UI", 9f, FontStyle.Regular); }
            catch { return SystemFonts.MenuFont; }
        }

        public void Dispose()
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _menu.Dispose();
            _icon.Dispose();
        }

        private sealed class DarkColorTable : ProfessionalColorTable
        {
            public static readonly Color MenuBg = Color.FromArgb(20, 26, 40);
            public static readonly Color BorderColor = Color.FromArgb(46, 58, 82);
            public static readonly Color MenuHover = Color.FromArgb(37, 51, 76);
            public static readonly Color MenuText = Color.FromArgb(236, 241, 248);
            public static readonly Color SeparatorColor = Color.FromArgb(40, 52, 74);
            public static readonly Color AccentBlue = Color.FromArgb(76, 141, 246);

            public override Color ToolStripDropDownBackground => MenuBg;
            public override Color ImageMarginGradientBegin => MenuBg;
            public override Color ImageMarginGradientMiddle => MenuBg;
            public override Color ImageMarginGradientEnd => MenuBg;
            public override Color MenuBorder => BorderColor;
            public override Color MenuItemBorder => Color.FromArgb(64, 96, 150);
            public override Color MenuItemSelected => MenuHover;
            public override Color MenuItemSelectedGradientBegin => MenuHover;
            public override Color MenuItemSelectedGradientEnd => MenuHover;
            public override Color MenuItemPressedGradientBegin => MenuHover;
            public override Color MenuItemPressedGradientEnd => MenuHover;
            public override Color SeparatorDark => SeparatorColor;
            public override Color SeparatorLight => MenuBg;
            public override Color CheckBackground => Color.FromArgb(38, 76, 141, 246);
            public override Color CheckSelectedBackground => Color.FromArgb(56, 76, 141, 246);
            public override Color CheckPressedBackground => Color.FromArgb(56, 76, 141, 246);
        }

        private sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
        {
            public DarkMenuRenderer() : base(new DarkColorTable())
            {
                RoundedEdges = false;
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled ? DarkColorTable.MenuText : Color.FromArgb(120, 148, 163, 184);
                base.OnRenderItemText(e);
            }

            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                e.ArrowColor = Color.FromArgb(180, 148, 163, 184);
                base.OnRenderArrow(e);
            }

            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                var r = e.ImageRectangle;
                var bgRect = new Rectangle(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
                using (var bg = new SolidBrush(Color.FromArgb(42, 76, 141, 246)))
                {
                    e.Graphics.FillRectangle(bg, bgRect);
                }
                using (var pen = new Pen(DarkColorTable.AccentBlue, 1.8f))
                {
                    e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    int x = bgRect.X + 4;
                    int y = bgRect.Y + bgRect.Height / 2;
                    e.Graphics.DrawLine(pen, x, y, x + 3, y + 3);
                    e.Graphics.DrawLine(pen, x + 3, y + 3, x + 9, y - 4);
                }
            }

            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                int y = e.Item.Height / 2;
                using (var pen = new Pen(DarkColorTable.SeparatorColor, 1f))
                {
                    e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
                }
            }

            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                using (var pen = new Pen(DarkColorTable.BorderColor, 1f))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
                }
            }
        }
    }
}
