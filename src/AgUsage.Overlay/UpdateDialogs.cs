using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using AgUsage.Core;

namespace AgUsage.Overlay
{
    internal static class UpdateDialogs
    {
        private static readonly Color BgDark = Color.FromArgb(18, 24, 38);
        private static readonly Color SurfaceDark = Color.FromArgb(26, 34, 52);
        private static readonly Color TextLight = Color.FromArgb(238, 242, 248);
        private static readonly Color TextMuted = Color.FromArgb(148, 163, 184);
        private static readonly Color AccentBlue = Color.FromArgb(76, 141, 246);

        public static void ShowStatusDialog(
            UpdateInfo info,
            AppSettings settings,
            Func<UpdateInfo> onRecheck,
            Action<string, bool> onLaunchInstallerAndExit,
            Action onOpenConfigFeed)
        {
            using (var form = CreateBaseForm("Actualizaciones · AG Usage Overlay", 470, 320))
            {
                var summaryLbl = new Label
                {
                    Location = new Point(20, 18),
                    Size = new Size(430, 175),
                    ForeColor = TextLight,
                    BackColor = SurfaceDark,
                    Padding = new Padding(12),
                    Font = new Font("Segoe UI", 9.2f),
                };

                var progressBar = new ProgressBar
                {
                    Location = new Point(20, 204),
                    Size = new Size(430, 18),
                    Style = ProgressBarStyle.Continuous,
                    Visible = false,
                };

                var statusLbl = new Label
                {
                    Location = new Point(20, 226),
                    Size = new Size(430, 20),
                    ForeColor = TextMuted,
                    Font = new Font("Segoe UI", 8.5f),
                };

                var btnAction = CreateButton("Descargar e instalar", 20, 258, 165, AccentBlue);
                var btnAgy = CreateButton("Actualizar CLI (agy)", 195, 258, 145, Color.FromArgb(51, 65, 85));
                var btnClose = CreateButton("Cerrar", 350, 258, 100, Color.FromArgb(40, 50, 70));

                Action<UpdateInfo> bind = u =>
                {
                    u = u ?? new UpdateInfo();
                    string localAgy = string.IsNullOrEmpty(u.LocalAgyVersion) ? "no detectado" : "v" + u.LocalAgyVersion;
                    string latestAgy = string.IsNullOrEmpty(u.LatestAgyVersion) ? "—" : "v" + u.LatestAgyVersion;
                    string latestApp = string.IsNullOrEmpty(u.LatestAppVersion) ? "—" : "v" + u.LatestAppVersion;
                    string latestModel = string.IsNullOrEmpty(u.LatestModelRelease) ? "—" : u.LatestModelRelease;

                    string overlayLine = u.OverlayUpdateAvailable
                        ? "AG Usage Overlay: v" + AppInfo.AppVersion + "  →  ¡Nueva v" + u.LatestOverlayVersion + " disponible!"
                        : "AG Usage Overlay: v" + AppInfo.AppVersion + " (actualizado"
                          + (string.IsNullOrWhiteSpace(settings.UpdateFeedUrl) ? " · sin feed remoto configurado)" : ")");

                    string agyLine = "Antigravity CLI (agy): local " + localAgy + "  ·  oficial " + latestAgy
                        + (u.AgyUpdateAvailable ? "  (¡actualización disponible!)" : "");

                    string compatLine = "Probado hasta agy v" + AppInfo.TestedAgyVersion
                        + (u.NewerAgyThanTested ? "  ·  ¡Hay una versión más nueva de Antigravity!" : "  ·  compatible");

                    string ecoLine = "Antigravity App oficial: " + latestApp + "  ·  Último modelo: " + latestModel;
                    string errLine = string.IsNullOrWhiteSpace(u.Error) ? "" : ("\nAviso: " + u.Error);
                    string notesLine = string.IsNullOrWhiteSpace(u.OverlayReleaseNotes) ? "" : ("\nNotas: " + u.OverlayReleaseNotes);

                    summaryLbl.Text = overlayLine + "\n\n" + agyLine + "\n" + compatLine + "\n" + ecoLine + errLine + notesLine;

                    bool canDownload = u.OverlayUpdateAvailable && !string.IsNullOrWhiteSpace(u.OverlayInstallerUrl);
                    btnAction.Text = canDownload ? "Instalar v" + u.LatestOverlayVersion : "Configurar feed…";
                    btnAction.Tag = canDownload ? u : null;
                };

                bind(info);

                btnAction.Click += async (_, __) =>
                {
                    var u = btnAction.Tag as UpdateInfo;
                    if (u == null)
                    {
                        form.Close();
                        onOpenConfigFeed?.Invoke();
                        return;
                    }

                    btnAction.Enabled = false;
                    btnAgy.Enabled = false;
                    progressBar.Visible = true;
                    progressBar.Value = 0;
                    statusLbl.Text = "Descargando instalador y verificando SHA-256…";

                    try
                    {
                        string path = await UpdateManager.DownloadAndVerifyInstallerAsync(
                            u.OverlayInstallerUrl,
                            u.OverlaySha256,
                            pct =>
                            {
                                if (!form.IsDisposed && form.IsHandleCreated)
                                {
                                    form.BeginInvoke((Action)(() =>
                                    {
                                        progressBar.Value = Math.Max(0, Math.Min(100, pct));
                                        statusLbl.Text = "Descargando… " + pct + " %";
                                    }));
                                }
                            },
                            CancellationToken.None);

                        statusLbl.Text = "Verificación SHA-256 OK. Iniciando instalador…";
                        form.Close();
                        onLaunchInstallerAndExit?.Invoke(path, true);
                    }
                    catch (Exception ex)
                    {
                        progressBar.Visible = false;
                        btnAction.Enabled = true;
                        btnAgy.Enabled = true;
                        statusLbl.Text = "Error: " + ex.Message;
                    }
                };

                btnAgy.Click += (_, __) => ShowUpdateAgyDialog();
                btnClose.Click += (_, __) => form.Close();

                form.Controls.Add(summaryLbl);
                form.Controls.Add(progressBar);
                form.Controls.Add(statusLbl);
                form.Controls.Add(btnAction);
                form.Controls.Add(btnAgy);
                form.Controls.Add(btnClose);
                form.CancelButton = btnClose;
                form.ShowDialog();
            }
        }

        public static string PromptUpdateFeedUrl(string currentUrl)
        {
            using (var form = CreateBaseForm("Configurar URL de actualizaciones", 470, 210))
            {
                var lbl = new Label
                {
                    Location = new Point(20, 16),
                    Size = new Size(430, 56),
                    ForeColor = TextLight,
                    Font = new Font("Segoe UI", 9f),
                    Text = "Pega una URL HTTPS de GitHub Releases API o un archivo update_manifest.json.\n"
                         + "Ejemplo: https://api.github.com/repos/USUARIO/REPO/releases/latest\n"
                         + "Déjalo vacío para comprobar solo versiones oficiales de Antigravity."
                };

                var tb = new TextBox
                {
                    Location = new Point(20, 82),
                    Size = new Size(430, 26),
                    BackColor = SurfaceDark,
                    ForeColor = TextLight,
                    BorderStyle = BorderStyle.FixedSingle,
                    Font = new Font("Segoe UI", 9.5f),
                    Text = currentUrl ?? ""
                };

                var errLbl = new Label
                {
                    Location = new Point(20, 114),
                    Size = new Size(430, 20),
                    ForeColor = Color.FromArgb(248, 113, 113),
                    Font = new Font("Segoe UI", 8.5f),
                };

                var btnOk = CreateButton("Guardar", 250, 146, 95, AccentBlue);
                var btnCancel = CreateButton("Cancelar", 355, 146, 95, Color.FromArgb(40, 50, 70));

                string result = null;
                btnOk.Click += (_, __) =>
                {
                    string v = (tb.Text ?? "").Trim();
                    if (!string.IsNullOrEmpty(v) && !UpdateManager.IsSafeHttpsUrl(v))
                    {
                        errLbl.Text = "La URL debe comenzar con https:// y ser válida.";
                        return;
                    }
                    result = v;
                    form.DialogResult = DialogResult.OK;
                    form.Close();
                };
                btnCancel.Click += (_, __) =>
                {
                    form.DialogResult = DialogResult.Cancel;
                    form.Close();
                };

                form.Controls.Add(lbl);
                form.Controls.Add(tb);
                form.Controls.Add(errLbl);
                form.Controls.Add(btnOk);
                form.Controls.Add(btnCancel);
                form.AcceptButton = btnOk;
                form.CancelButton = btnCancel;

                return form.ShowDialog() == DialogResult.OK ? result : null;
            }
        }

        public static void ShowUpdateAgyDialog()
        {
            const string psCmd = "irm https://antigravity.google/cli/install.ps1 | iex";
            using (var form = CreateBaseForm("Actualizar Antigravity CLI (agy)", 470, 215))
            {
                var lbl = new Label
                {
                    Location = new Point(20, 16),
                    Size = new Size(430, 56),
                    ForeColor = TextLight,
                    Font = new Font("Segoe UI", 9f),
                    Text = "Comando oficial de Google Antigravity para instalar o actualizar «agy» en Windows:\n"
                         + "Puedes ejecutarlo en PowerShell o abrir la documentación oficial."
                };

                var tb = new TextBox
                {
                    Location = new Point(20, 80),
                    Size = new Size(430, 26),
                    BackColor = SurfaceDark,
                    ForeColor = Color.FromArgb(147, 197, 253),
                    BorderStyle = BorderStyle.FixedSingle,
                    ReadOnly = true,
                    Font = new Font("Consolas", 9.5f),
                    Text = psCmd
                };

                var btnRun = CreateButton("Ejecutar en PowerShell", 20, 130, 170, AccentBlue);
                var btnCopy = CreateButton("Copiar comando", 200, 130, 125, Color.FromArgb(51, 65, 85));
                var btnDocs = CreateButton("Abrir guía", 335, 130, 115, Color.FromArgb(40, 50, 70));

                btnRun.Click += (_, __) =>
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = "powershell.exe",
                            Arguments = "-NoExit -ExecutionPolicy Bypass -Command \"" + psCmd + "\"",
                            UseShellExecute = true,
                        });
                        form.Close();
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show("No se pudo abrir PowerShell: " + ex.Message, "AG Usage Overlay");
                    }
                };

                btnCopy.Click += (_, __) =>
                {
                    try
                    {
                        Clipboard.SetText(psCmd);
                        btnCopy.Text = "¡Copiado!";
                    }
                    catch { }
                };

                btnDocs.Click += (_, __) =>
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = "https://antigravity.google/docs/cli/install/",
                            UseShellExecute = true,
                        });
                    }
                    catch { }
                };

                form.Controls.Add(lbl);
                form.Controls.Add(tb);
                form.Controls.Add(btnRun);
                form.Controls.Add(btnCopy);
                form.Controls.Add(btnDocs);
                form.ShowDialog();
            }
        }

        public static void PromptLocalInstallerUpdate(Action<string, bool> onLaunchInstallerAndExit)
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "Seleccionar instalador de actualización (AGUsageOverlay_Setup_*.exe)";
                dlg.Filter = "Instalador AG Usage Overlay (*.exe)|*.exe";
                dlg.CheckFileExists = true;
                if (dlg.ShowDialog() != DialogResult.OK || string.IsNullOrWhiteSpace(dlg.FileName))
                    return;

                if (!UpdateManager.IsValidPeExecutable(dlg.FileName))
                {
                    MessageBox.Show(
                        "El archivo seleccionado no es un ejecutable .exe válido de Windows.",
                        "AG Usage Overlay",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return;
                }

                string sha = "";
                try { sha = UpdateManager.ComputeSha256Hex(dlg.FileName); } catch { }

                var confirm = MessageBox.Show(
                    "Se instalará la actualización desde:\n" + Path.GetFileName(dlg.FileName)
                    + (string.IsNullOrEmpty(sha) ? "" : ("\n\nSHA-256:\n" + sha))
                    + "\n\nLa aplicación se cerrará y volverá a abrir automáticamente al terminar.",
                    "Confirmar actualización",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);

                if (confirm == DialogResult.Yes)
                {
                    onLaunchInstallerAndExit?.Invoke(dlg.FileName, true);
                }
            }
        }

        private static Form CreateBaseForm(string title, int width, int height)
        {
            return new Form
            {
                Text = title,
                ClientSize = new Size(width, height),
                StartPosition = FormStartPosition.CenterScreen,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = true,
                TopMost = true,
                BackColor = BgDark,
                ForeColor = TextLight,
            };
        }

        private static Button CreateButton(string text, int x, int y, int w, Color bg)
        {
            var btn = new Button
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(w, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = bg,
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                Cursor = Cursors.Hand,
            };
            btn.FlatAppearance.BorderSize = 0;
            return btn;
        }
    }
}
