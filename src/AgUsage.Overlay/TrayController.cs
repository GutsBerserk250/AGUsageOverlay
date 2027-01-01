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
        private readonly Action _onToggleMinimize;
        private readonly Func<bool> _isOverlayVisible;
        private readonly Action _onRefreshNow;
        private readonly Action _onCheckUpdatesNow;
        private readonly Action _onOpenUpdateDialog;
        private readonly Action _onInstallLocalUpdate;
        private readonly Action _onConfigureUpdateFeed;
        private readonly Action _onUpdateAgyCli;
        private readonly Action<bool> _onMenuSuspendTopMost;
        private readonly Action<bool> _onDialogSuspendTopMost;
        private readonly Action _onResetLayout;
        private readonly Action _onSettingsChanged;
        private readonly Action _onExit;
        private readonly Action _onClearCompleted;
        private readonly Func<int> _getCompletedCount;
        private readonly Func<bool> _isClickThroughHotkeyRegistered;

        private ToolStripMenuItem _toggleItem;
        private ToolStripMenuItem _minimizeItem;
        private ToolStripMenuItem _clearCompletedItem;
        private ToolStripMenuItem _swallowItem;
        private ToolStripMenuItem _clickThroughItem;
        private ToolStripMenuItem _snapToEdgeItem;
        private ToolStripMenuItem _hoverToPeekItem;
        private ToolStripMenuItem _breakdownItem;
        private ToolStripMenuItem _compactItem;
        private ToolStripMenuItem _projectActivityItem;
        private ToolStripMenuItem _autoStartItem;
        private ToolStripMenuItem _autoUpdateItem;
        private ToolStripMenuItem _updateStatusItem;
        private ToolStripMenuItem _realtimeMenu;
        private ToolStripMenuItem _intervalMenu;
        private ToolStripMenuItem _weekMenu;
        private ToolStripMenuItem _hotkeyMenu;
        private ToolStripMenuItem _opacityMenu;
        private ToolStripMenuItem _scaleMenu;
        private ToolStripMenuItem _updatesMenu;
        private ToolStripMenuItem _agyPathItem;

        private UpdateInfo _latestUpdates = new UpdateInfo();
        private string _lastTooltipBase = "Antigravity Usage Overlay";

        public TrayController(
            AppSettings settings,
            Func<bool> isOverlayVisible,
            Action onToggleOverlay,
            Action onToggleMinimize,
            Action onRefreshNow,
            Action onCheckUpdatesNow,
            Action onOpenUpdateDialog,
            Action onInstallLocalUpdate,
            Action onConfigureUpdateFeed,
            Action onUpdateAgyCli,
            Action<bool> onMenuSuspendTopMost,
            Action<bool> onDialogSuspendTopMost,
            Action onResetLayout,
            Action onSettingsChanged,
            Action onExit,
            Action onClearCompleted = null,
            Func<int> getCompletedCount = null,
            Func<bool> isClickThroughHotkeyRegistered = null)
        {
            _settings = settings ?? new AppSettings();
            _isOverlayVisible = isOverlayVisible;
            _onToggleOverlay = onToggleOverlay;
            _onToggleMinimize = onToggleMinimize;
            _onRefreshNow = onRefreshNow;
            _onCheckUpdatesNow = onCheckUpdatesNow;
            _onOpenUpdateDialog = onOpenUpdateDialog;
            _onInstallLocalUpdate = onInstallLocalUpdate;
            _onConfigureUpdateFeed = onConfigureUpdateFeed;
            _onUpdateAgyCli = onUpdateAgyCli;
            _onMenuSuspendTopMost = onMenuSuspendTopMost;
            _onDialogSuspendTopMost = onDialogSuspendTopMost;
            _onResetLayout = onResetLayout;
            _onSettingsChanged = onSettingsChanged;
            _onExit = onExit;
            _onClearCompleted = onClearCompleted;
            _getCompletedCount = getCompletedCount;
            _isClickThroughHotkeyRegistered = isClickThroughHotkeyRegistered;

            _icon = LoadEmbeddedIcon();
            _menu = BuildMenu();

            _notifyIcon = new NotifyIcon
            {
                Icon = _icon,
                ContextMenuStrip = _menu,
                Text = ClickThroughPolicy.FormatNotifyIconText(_lastTooltipBase, _settings.ClickThrough),
                Visible = true
            };
            _notifyIcon.DoubleClick += (_, __) => _onToggleOverlay?.Invoke();

            RefreshMenuChecks();
        }

        public ContextMenuStrip ContextMenu => _menu;

        public bool IsMenuOpen => _menu != null && !_menu.IsDisposed && _menu.Visible;

        public void ShowContextMenuAt(Point screenPoint)
        {
            RefreshMenuChecks();
            // Idempotent menu suspension BEFORE showing the popup so the menu NEVER falls behind the overlay
            // and NEVER leaks a ref-count when menu.Opening also fires.
            try { _onMenuSuspendTopMost?.Invoke(true); } catch { }

            try
            {
                if (!_menu.IsHandleCreated)
                    _menu.CreateControl();
                NativeMethods.SetForegroundWindow(_menu.Handle);
            }
            catch { }

            _menu.Show(screenPoint);
            PromoteMenuTopMost(_menu);
        }

        private static void PromoteMenuTopMost(ToolStripDropDown dropDown)
        {
            if (dropDown == null || dropDown.IsDisposed || !dropDown.IsHandleCreated)
                return;
            try
            {
                NativeMethods.SetWindowPos(
                    dropDown.Handle,
                    NativeMethods.HWND_TOPMOST,
                    0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                NativeMethods.SetForegroundWindow(dropDown.Handle);
            }
            catch { }
        }

        private void WireTopMostDropDown(ToolStripMenuItem parent)
        {
            if (parent == null || parent.DropDown == null) return;
            parent.DropDown.Opened += (s, _) => PromoteMenuTopMost(s as ToolStripDropDown);
        }

        public void UpdateTooltip(UsageState state)
        {
            if (state != null && state.Updates != null)
                _latestUpdates = state.Updates;
            _lastTooltipBase = BuildCompactTooltip(state);
            ApplyNotifyIconText();
        }

        private void ApplyNotifyIconText()
        {
            if (_notifyIcon == null) return;
            string tip = ClickThroughPolicy.FormatNotifyIconText(_lastTooltipBase, _settings.ClickThrough);
            try { _notifyIcon.Text = tip; } catch { }
        }

        private static string BuildCompactTooltip(UsageState state)
        {
            if (state == null) return "AG Usage Overlay";

            string parts = (state.Activity != null && state.Activity.RunningCount > 0)
                ? "• " + state.Activity.RunningCount + " activo" + (state.Activity.RunningCount > 1 ? "s" : "")
                : "AG Usage";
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
            _minimizeItem.Text = _settings.Minimized ? "Restaurar tamaño completo" : "Minimizar (mini-barra)";
            if (_clearCompletedItem != null)
            {
                int completedCount = _getCompletedCount != null ? _getCompletedCount() : 0;
                _clearCompletedItem.Enabled = completedCount > 0;
            }

            _swallowItem.Checked = _settings.SwallowHotkey;
            _clickThroughItem.Text = ClickThroughPolicy.FormatMenuItemText(IsClickThroughHotkeyRegistered());
            _clickThroughItem.Checked = _settings.ClickThrough;
            _snapToEdgeItem.Checked = _settings.SnapToEdge;
            _hoverToPeekItem.Checked = _settings.HoverToPeek;
            ApplyNotifyIconText();
            _breakdownItem.Checked = _settings.ShowTokenBreakdown;
            _compactItem.Checked = _settings.Compact;
            _projectActivityItem.Checked = _settings.ShowProjectActivity;
            _autoStartItem.Checked = _settings.StartWithWindows;
            _autoUpdateItem.Checked = _settings.AutoCheckUpdates;

            foreach (ToolStripItem raw in _realtimeMenu.DropDownItems)
            {
                var item = raw as ToolStripMenuItem;
                if (item != null) item.Checked = Equals(item.Tag, _settings.RealtimePollSeconds);
            }

            foreach (ToolStripItem raw in _intervalMenu.DropDownItems)
            {
                var item = raw as ToolStripMenuItem;
                if (item != null) item.Checked = Equals(item.Tag, _settings.QuotaRefreshSeconds);
            }

            foreach (ToolStripItem raw in _weekMenu.DropDownItems)
            {
                var item = raw as ToolStripMenuItem;
                if (item != null) item.Checked = Equals(item.Tag, _settings.WeekMode);
            }

            foreach (ToolStripItem raw in _hotkeyMenu.DropDownItems)
            {
                var item = raw as ToolStripMenuItem;
                if (item != null) item.Checked = Equals(item.Tag, _settings.Hotkey);
            }

            foreach (ToolStripItem raw in _opacityMenu.DropDownItems)
            {
                var item = raw as ToolStripMenuItem;
                if (item != null) item.Checked = Equals(item.Tag, _settings.OpacityPercent);
            }

            foreach (ToolStripItem raw in _scaleMenu.DropDownItems)
            {
                var item = raw as ToolStripMenuItem;
                if (item != null && item.Tag is int)
                    item.Checked = _settings.OverlayWidth == 0 && Equals(item.Tag, _settings.ScalePercent);
            }

            string sizeSuffix = _settings.OverlayWidth > 0
                ? " (" + _settings.OverlayWidth + " px)"
                : " (" + _settings.ScalePercent + " %)";
            _scaleMenu.Text = "Tamaño" + sizeSuffix;

            _agyPathItem.Text = string.IsNullOrWhiteSpace(_settings.AgyPath)
                ? "Ruta de agy… (auto)"
                : "Ruta de agy… (" + Path.GetFileName(_settings.AgyPath) + ")";

            if (_latestUpdates != null && _latestUpdates.OverlayUpdateAvailable)
            {
                _updatesMenu.Text = "Actualizaciones (¡v" + _latestUpdates.LatestOverlayVersion + "!)";
                _updateStatusItem.Text = "Nueva versión v" + _latestUpdates.LatestOverlayVersion + " · Ver detalles…";
            }
            else if (_latestUpdates != null && _latestUpdates.AgyUpdateAvailable)
            {
                _updatesMenu.Text = "Actualizaciones (CLI v" + _latestUpdates.LatestAgyVersion + ")";
                _updateStatusItem.Text = "Antigravity CLI v" + _latestUpdates.LatestAgyVersion + " disponible…";
            }
            else
            {
                _updatesMenu.Text = "Actualizaciones (v" + AppInfo.AppVersion + ")";
                string agyTag = (_latestUpdates != null && !string.IsNullOrEmpty(_latestUpdates.LocalAgyVersion))
                    ? " · agy v" + _latestUpdates.LocalAgyVersion
                    : "";
                _updateStatusItem.Text = "Estado: v" + AppInfo.AppVersion + agyTag + " · Ver…";
            }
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

            menu.Opening += (_, __) =>
            {
                RefreshMenuChecks();
                try { _onMenuSuspendTopMost?.Invoke(true); } catch { }
            };
            menu.Opened += (s, _) => PromoteMenuTopMost(s as ToolStripDropDown);
            menu.Closed += (_, __) =>
            {
                try { _onMenuSuspendTopMost?.Invoke(false); } catch { }
            };

            _toggleItem = new ToolStripMenuItem("Mostrar / Ocultar (+)", null, (_, __) => _onToggleOverlay?.Invoke())
            {
                Font = new Font(menu.Font, FontStyle.Bold)
            };
            menu.Items.Add(_toggleItem);

            _minimizeItem = new ToolStripMenuItem("Minimizar (mini-barra)", null, (_, __) => _onToggleMinimize?.Invoke());
            menu.Items.Add(_minimizeItem);

            menu.Items.Add(new ToolStripMenuItem("Actualizar ahora", null, (_, __) => _onRefreshNow?.Invoke()));
            _clearCompletedItem = new ToolStripMenuItem("Limpiar finalizados", null, (_, __) => _onClearCompleted?.Invoke());
            menu.Items.Add(_clearCompletedItem);
            menu.Items.Add(new ToolStripSeparator());

            // Actualización en vivo (tokens + proyectos)
            _realtimeMenu = new ToolStripMenuItem("Actualización en vivo");
            AddRealtimeItem(_realtimeMenu, "1 s (ultra)", 1);
            AddRealtimeItem(_realtimeMenu, "2 s (tiempo real)", 2);
            AddRealtimeItem(_realtimeMenu, "5 s (balanceado)", 5);
            AddRealtimeItem(_realtimeMenu, "15 s (ahorro)", 15);
            WireTopMostDropDown(_realtimeMenu);
            menu.Items.Add(_realtimeMenu);

            // Intervalo de cuota (agy)
            _intervalMenu = new ToolStripMenuItem("Intervalo de cuota");
            AddIntervalItem(_intervalMenu, "15 s (rápido)", 15);
            AddIntervalItem(_intervalMenu, "30 s", 30);
            AddIntervalItem(_intervalMenu, "1 min", 60);
            AddIntervalItem(_intervalMenu, "2 min", 120);
            AddIntervalItem(_intervalMenu, "5 min", 300);
            WireTopMostDropDown(_intervalMenu);
            menu.Items.Add(_intervalMenu);

            // Semana
            _weekMenu = new ToolStripMenuItem("Semana");
            AddWeekItem(_weekMenu, "Ciclo de cuota", WeekMode.QuotaCycle);
            AddWeekItem(_weekMenu, "Últimos 7 días", WeekMode.Rolling7Days);
            AddWeekItem(_weekMenu, "Desde el lunes", WeekMode.CalendarWeekMonday);
            WireTopMostDropDown(_weekMenu);
            menu.Items.Add(_weekMenu);

            // Tecla
            _hotkeyMenu = new ToolStripMenuItem("Tecla");
            AddHotkeyItem(_hotkeyMenu, "+ cualquiera", HotkeyMode.PlusAny);
            AddHotkeyItem(_hotkeyMenu, "+ numérico", HotkeyMode.NumpadPlus);
            AddHotkeyItem(_hotkeyMenu, "Ctrl + +", HotkeyMode.CtrlPlus);
            AddHotkeyItem(_hotkeyMenu, "Alt + +", HotkeyMode.AltPlus);
            WireTopMostDropDown(_hotkeyMenu);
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
            WireTopMostDropDown(_opacityMenu);
            menu.Items.Add(_opacityMenu);

            // Tamaño
            _scaleMenu = new ToolStripMenuItem("Tamaño");
            foreach (int sc in new[] { 85, 100, 115, 130, 150 })
            {
                int val = sc;
                var it = new ToolStripMenuItem(val + " %", null, (_, __) =>
                {
                    _settings.ScalePercent = val;
                    _settings.OverlayWidth = 0;
                    NotifyChanged();
                }) { Tag = val };
                _scaleMenu.DropDownItems.Add(it);
            }
            _scaleMenu.DropDownItems.Add(new ToolStripSeparator());
            _scaleMenu.DropDownItems.Add(new ToolStripMenuItem("Restablecer tamaño y posición", null, (_, __) =>
            {
                if (_onResetLayout != null)
                {
                    _onResetLayout();
                }
                else
                {
                    _settings.ScalePercent = 100;
                    _settings.OverlayWidth = 0;
                    _settings.HasSavedPosition = false;
                    _settings.OverlayX = -1;
                    _settings.OverlayY = -1;
                    NotifyChanged();
                }
            }));
            WireTopMostDropDown(_scaleMenu);
            menu.Items.Add(_scaleMenu);

            _clickThroughItem = new ToolStripMenuItem(ClickThroughPolicy.FormatMenuItemText(IsClickThroughHotkeyRegistered()), null, (_, __) =>
            {
                _settings.ClickThrough = !_settings.ClickThrough;
                NotifyChanged();
            });
            menu.Items.Add(_clickThroughItem);

            _snapToEdgeItem = new ToolStripMenuItem("Ajustar a bordes (Snap)", null, (_, __) =>
            {
                _settings.SnapToEdge = !_settings.SnapToEdge;
                NotifyChanged();
            });
            menu.Items.Add(_snapToEdgeItem);

            _hoverToPeekItem = new ToolStripMenuItem("Atenuar al pasar el ratón (Hover-to-Peek)", null, (_, __) =>
            {
                _settings.HoverToPeek = !_settings.HoverToPeek;
                NotifyChanged();
            });
            menu.Items.Add(_hoverToPeekItem);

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

            _projectActivityItem = new ToolStripMenuItem("Mostrar actividad de proyectos", null, (_, __) =>
            {
                _settings.ShowProjectActivity = !_settings.ShowProjectActivity;
                NotifyChanged();
            });
            menu.Items.Add(_projectActivityItem);

            menu.Items.Add(new ToolStripSeparator());

            // Actualizaciones
            _updatesMenu = new ToolStripMenuItem("Actualizaciones (v" + AppInfo.AppVersion + ")");
            _updateStatusItem = new ToolStripMenuItem("Ver estado y versiones…", null, (_, __) => _onOpenUpdateDialog?.Invoke());
            _updatesMenu.DropDownItems.Add(_updateStatusItem);
            _updatesMenu.DropDownItems.Add(new ToolStripMenuItem("Buscar actualizaciones ahora", null, (_, __) => _onCheckUpdatesNow?.Invoke()));
            _updatesMenu.DropDownItems.Add(new ToolStripSeparator());
            _updatesMenu.DropDownItems.Add(new ToolStripMenuItem("Instalar actualización desde archivo (.exe)…", null, (_, __) => _onInstallLocalUpdate?.Invoke()));
            _updatesMenu.DropDownItems.Add(new ToolStripMenuItem("Actualizar Antigravity CLI (agy)…", null, (_, __) => _onUpdateAgyCli?.Invoke()));
            _updatesMenu.DropDownItems.Add(new ToolStripMenuItem("Configurar URL de actualizaciones…", null, (_, __) => _onConfigureUpdateFeed?.Invoke()));
            _updatesMenu.DropDownItems.Add(new ToolStripSeparator());
            _autoUpdateItem = new ToolStripMenuItem("Buscar automáticamente", null, (_, __) =>
            {
                _settings.AutoCheckUpdates = !_settings.AutoCheckUpdates;
                NotifyChanged();
            });
            _updatesMenu.DropDownItems.Add(_autoUpdateItem);
            WireTopMostDropDown(_updatesMenu);
            menu.Items.Add(_updatesMenu);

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

        private void AddRealtimeItem(ToolStripMenuItem parent, string label, int seconds)
        {
            parent.DropDownItems.Add(new ToolStripMenuItem(label, null, (_, __) =>
            {
                _settings.RealtimePollSeconds = seconds;
                NotifyChanged();
            }) { Tag = seconds });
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
            try { _onDialogSuspendTopMost?.Invoke(true); } catch { }
            try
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
            finally
            {
                try { _onDialogSuspendTopMost?.Invoke(false); } catch { }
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

        private bool IsClickThroughHotkeyRegistered()
        {
            return _isClickThroughHotkeyRegistered != null && _isClickThroughHotkeyRegistered();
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
