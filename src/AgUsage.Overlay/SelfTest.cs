using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using AgUsage.Core;

namespace AgUsage.Overlay
{
    internal static class SelfTest
    {
        public static int Run(string outDir)
        {
            if (string.IsNullOrWhiteSpace(outDir))
                outDir = Path.Combine(Path.GetTempPath(), "ag_usage_selftest");

            Directory.CreateDirectory(outDir);

            var nowUtc = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
            var settings = new AppSettings
            {
                ScalePercent = 100,
                OpacityPercent = 94,
                ShowTokenBreakdown = true,
                Compact = false,
                Hotkey = HotkeyMode.PlusAny,
                WeekMode = WeekMode.QuotaCycle
            };

            var demoState = BuildDemoState(nowUtc);

            // Render standard demo + alias overlay_main.png & overlay.png
            RenderToFile(demoState, settings, nowUtc, Path.Combine(outDir, "overlay_demo.png"));
            File.Copy(
                Path.Combine(outDir, "overlay_demo.png"),
                Path.Combine(outDir, "overlay_main.png"),
                true);
            File.Copy(
                Path.Combine(outDir, "overlay_demo.png"),
                Path.Combine(outDir, "overlay.png"),
                true);

            // Compact variant
            var compactSettings = new AppSettings
            {
                ScalePercent = 100,
                OpacityPercent = 94,
                ShowTokenBreakdown = false,
                Compact = true,
                Hotkey = HotkeyMode.PlusAny,
                WeekMode = WeekMode.QuotaCycle
            };
            RenderToFile(demoState, compactSettings, nowUtc, Path.Combine(outDir, "overlay_compact.png"));

            // CLI missing variant
            var cliMissing = new UsageState
            {
                UpdatedUtc = nowUtc.AddSeconds(-8),
                Quota = new QuotaSnapshot { Status = QuotaStatus.CliNotInstalled, FetchedUtc = nowUtc },
                Tokens = demoState.Tokens
            };
            RenderToFile(cliMissing, settings, nowUtc, Path.Combine(outDir, "overlay_cli_missing.png"));

            // Not signed in variant
            var notSignedIn = new UsageState
            {
                UpdatedUtc = nowUtc.AddSeconds(-15),
                Quota = new QuotaSnapshot { Status = QuotaStatus.NotSignedIn, FetchedUtc = nowUtc },
                Tokens = demoState.Tokens
            };
            RenderToFile(notSignedIn, settings, nowUtc, Path.Combine(outDir, "overlay_not_signed_in.png"));

            // Empty history variant
            var emptyHistory = new UsageState
            {
                UpdatedUtc = nowUtc.AddSeconds(-4),
                Quota = demoState.Quota,
                Tokens = new TokenReport
                {
                    WindowStartUtc = nowUtc.AddDays(-7),
                    WindowEndUtc = nowUtc,
                    Mode = WeekMode.QuotaCycle,
                    ScannedUtc = nowUtc
                }
            };
            RenderToFile(emptyHistory, settings, nowUtc, Path.Combine(outDir, "overlay_empty_history.png"));

            // Minimized floating pill variant
            var minSettings = new AppSettings
            {
                ScalePercent = 100,
                OpacityPercent = 94,
                Minimized = true,
                Hotkey = HotkeyMode.PlusAny,
                WeekMode = WeekMode.QuotaCycle
            };
            RenderToFile(demoState, minSettings, nowUtc, Path.Combine(outDir, "overlay_minimized.png"));

            // Update notice banner + wide mouse-resized variant
            var updateState = BuildDemoState(nowUtc);
            updateState.Updates = new UpdateInfo
            {
                OverlayUpdateAvailable = true,
                LatestOverlayVersion = "1.3.0",
                LocalAgyVersion = "1.5.22",
                LatestAgyVersion = "1.6.7",
                AgyUpdateAvailable = true,
                CheckedUtc = nowUtc
            };
            var wideSettings = new AppSettings
            {
                ScalePercent = 100,
                OverlayWidth = 460,
                OpacityPercent = 94,
                ShowTokenBreakdown = true,
                Hotkey = HotkeyMode.PlusAny,
                WeekMode = WeekMode.QuotaCycle
            };
            RenderToFile(updateState, wideSettings, nowUtc, Path.Combine(outDir, "overlay_update_wide.png"));

            // Finished / stopped project state (RunningCount = 0)
            var finishedState = BuildDemoState(nowUtc);
            finishedState.Activity = new ActivityReport
            {
                ScannedUtc = nowUtc,
                RunningCount = 0,
                Projects = new List<ProjectActivity>
                {
                    new ProjectActivity
                    {
                        SessionId = "demo-done-01",
                        ProjectName = "AGUsageOverlay",
                        TaskTitle = "Monitor en tiempo real y TopMost",
                        CurrentAction = "Tarea completada (6/6) · detenido",
                        Client = "App",
                        ModelDisplay = "Gemini Neon",
                        Status = ProjectActivityStatus.Completed,
                        CompletedSteps = 6,
                        TotalSteps = 6,
                        StepCount = 22,
                        SessionTokens = 310_000,
                        LastActivityUtc = nowUtc.AddSeconds(-8),
                    }
                }
            };
            RenderToFile(finishedState, settings, nowUtc, Path.Combine(outDir, "overlay_finished_idle.png"));

            // Narrow width variant (long project/agent names + XHigh/High/Low tier pills)
            var narrowState = BuildNarrowState(nowUtc);
            var narrowSettings = new AppSettings
            {
                ScalePercent = 100,
                OverlayWidth = OverlayRenderer.MinLogicalWidth,
                OpacityPercent = 94,
                ShowTokenBreakdown = true,
                Compact = false,
                Hotkey = HotkeyMode.PlusAny,
                WeekMode = WeekMode.QuotaCycle
            };
            RenderToFile(narrowState, narrowSettings, nowUtc, Path.Combine(outDir, "overlay_narrow.png"));

            // Waiting-for-user variant (non-live freshness + QuotaRefreshing header/line check)
            var waitingState = BuildWaitingState(nowUtc);
            RenderToFile(waitingState, settings, nowUtc, Path.Combine(outDir, "overlay_waiting.png"));

            // Validate Phase 2.6 layout hitboxes for "Limpiar", individual "×", and section collapse
            ValidateDismissLayoutAndCollapse(demoState, narrowState, waitingState, finishedState, settings, narrowSettings, nowUtc);

            // Validate Lote 4A smart update banner layout, dismiss '×' containment, and dismissal collapse
            ValidateUpdateBannerLayout(demoState, updateState, settings, wideSettings, narrowSettings, nowUtc);

            // Render and validate DPI scaling variants (100% / 125% / 150%)
            try
            {
                int w100 = RenderDpiVariantAndValidate(demoState, settings, nowUtc, 1.0f, Path.Combine(outDir, "overlay_dpi100.png"), "dpi100");
                int w125 = RenderDpiVariantAndValidate(demoState, settings, nowUtc, 1.25f, Path.Combine(outDir, "overlay_dpi125.png"), "dpi125");
                int w150 = RenderDpiVariantAndValidate(demoState, settings, nowUtc, 1.5f, Path.Combine(outDir, "overlay_dpi150.png"), "dpi150");

                double expected125 = Math.Round(w100 * 1.25);
                double expected150 = Math.Round(w100 * 1.50);
                if (Math.Abs(w125 - expected125) > 2)
                    throw new InvalidOperationException("DPI 125% width mismatch: got " + w125 + ", expected ~" + expected125 + " (base=" + w100 + ").");
                if (Math.Abs(w150 - expected150) > 2)
                    throw new InvalidOperationException("DPI 150% width mismatch: got " + w150 + ", expected ~" + expected150 + " (base=" + w100 + ").");

                ValidateLayoutAtDpi(updateState, wideSettings, nowUtc, 1.25f, "update_dpi125");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("SELFTEST ERROR (DPI): " + ex.Message);
                return 1;
            }

            // Verify all required selftest PNG outputs exist and have valid dimensions
            string[] required =
            {
                "overlay_demo.png",
                "overlay_compact.png",
                "overlay_minimized.png",
                "overlay_narrow.png",
                "overlay_waiting.png",
                "overlay_dpi100.png",
                "overlay_dpi125.png",
                "overlay_dpi150.png"
            };
            for (int i = 0; i < required.Length; i++)
            {
                string full = Path.Combine(outDir, required[i]);
                if (!File.Exists(full))
                    throw new InvalidOperationException("Missing selftest output: " + required[i]);
                using (var img = Image.FromFile(full))
                {
                    if (img.Width <= 0 || img.Height <= 0)
                        throw new InvalidOperationException("Invalid selftest image dimensions: " + required[i]);
                }
            }

            var selftestTxt = Path.Combine(outDir, "selftest.txt");
            File.WriteAllText(selftestTxt, "OK\n");
            return 0;
        }

        private static UsageState BuildNarrowState(DateTime nowUtc)
        {
            var baseState = BuildDemoState(nowUtc);
            baseState.UpdatedUtc = nowUtc.AddSeconds(-4);
            baseState.Activity = new ActivityReport
            {
                ScannedUtc = nowUtc,
                RunningCount = 1,
                Projects = new List<ProjectActivity>
                {
                    new ProjectActivity
                    {
                        SessionId = "narrow-root-01",
                        ProjectName = "AGUsageOverlay_Monitor_Estrecho_Largo",
                        TaskTitle = "Validación de recorte y pills a la derecha",
                        CurrentAction = "Comprobando margen interno en ancho mínimo…",
                        Client = "App",
                        ModelDisplay = "Gemini Carbon (XHigh)",
                        TierDisplay = "XHigh",
                        Status = ProjectActivityStatus.Running,
                        CompletedSteps = 3,
                        TotalSteps = 7,
                        StepCount = 42,
                        SessionTokens = 1_240_000,
                        LastActivityUtc = nowUtc.AddSeconds(-2),
                        Agents = new List<AgentActivity>
                        {
                            new AgentActivity
                            {
                                SessionId = "narrow-root-01",
                                IsSubagent = false,
                                Label = "Orquestador Principal Extra Largo",
                                Status = ProjectActivityStatus.Running,
                                ModelDisplay = "Gemini Carbon",
                                TierDisplay = "XHigh",
                                LastActivityUtc = nowUtc.AddSeconds(-2),
                            },
                            new AgentActivity
                            {
                                SessionId = "ae3544ce-1122-3344-5566-778899aabbcc",
                                ParentSessionId = "narrow-root-01",
                                IsSubagent = true,
                                Label = "ae3544ce",
                                Status = ProjectActivityStatus.Running,
                                ModelDisplay = "Gemini Neon",
                                TierDisplay = "High",
                                LastActivityUtc = nowUtc.AddSeconds(-3),
                            },
                            new AgentActivity
                            {
                                SessionId = "narrow-sub-02",
                                ParentSessionId = "narrow-root-01",
                                IsSubagent = true,
                                Label = "Auditor Seguridad Ultra Detallado",
                                Status = ProjectActivityStatus.Waiting,
                                ModelDisplay = "Gemini Helium",
                                TierDisplay = "Low",
                                LastActivityUtc = nowUtc.AddSeconds(-4),
                            },
                        }
                    },
                    new ProjectActivity
                    {
                        SessionId = "narrow-done-01",
                        ProjectName = "AGUsageOverlay_Proyecto_Finalizado_Largo",
                        TaskTitle = "Revisión visual del botón × sin solapamiento",
                        CurrentAction = "Tarea finalizada · sistema detenido",
                        Client = "App",
                        ModelDisplay = "Gemini Helium",
                        Status = ProjectActivityStatus.Completed,
                        CompletedSteps = 0,
                        TotalSteps = 0,
                        StepCount = 14,
                        SessionTokens = 185_000,
                        LastActivityUtc = nowUtc.AddSeconds(-42),
                    }
                }
            };
            return baseState;
        }

        private static void ValidateDismissLayoutAndCollapse(
            UsageState demoState,
            UsageState narrowState,
            UsageState waitingState,
            UsageState finishedState,
            AppSettings settings,
            AppSettings narrowSettings,
            DateTime nowUtc)
        {
            using (var demoRes = DisposableRender(demoState, settings, nowUtc, out var demoLayout))
            {
                if (demoLayout.ClearCompletedRect.IsEmpty)
                    throw new InvalidOperationException("overlay_demo must expose ClearCompletedRect.");
                if (demoLayout.DismissProjectHits.Count != 1 || demoLayout.DismissProjectHits[0].SessionId != "demo-recent-02")
                    throw new InvalidOperationException("overlay_demo must expose exactly 1 dismiss '×' button on Completed project demo-recent-02.");
                EnsureRectInside(demoLayout.ClearCompletedRect, demoRes.Width, demoRes.Height, "demo.ClearCompletedRect");
                EnsureRectInside(demoLayout.DismissProjectHits[0].Rect, demoRes.Width, demoRes.Height, "demo.DismissProjectHits[0]");
            }

            using (var narrowRes = DisposableRender(narrowState, narrowSettings, nowUtc, out var narrowLayout))
            {
                if (narrowLayout.ClearCompletedRect.IsEmpty)
                    throw new InvalidOperationException("overlay_narrow must expose ClearCompletedRect.");
                if (narrowLayout.DismissProjectHits.Count != 1 || narrowLayout.DismissProjectHits[0].SessionId != "narrow-done-01")
                    throw new InvalidOperationException("overlay_narrow must expose exactly 1 dismiss '×' button on Completed project narrow-done-01.");
                EnsureRectInside(narrowLayout.ClearCompletedRect, narrowRes.Width, narrowRes.Height, "narrow.ClearCompletedRect");
                EnsureRectInside(narrowLayout.DismissProjectHits[0].Rect, narrowRes.Width, narrowRes.Height, "narrow.DismissProjectHits[0]");
            }

            using (var waitRes = DisposableRender(waitingState, settings, nowUtc, out var waitLayout))
            {
                if (!waitLayout.ClearCompletedRect.IsEmpty)
                    throw new InvalidOperationException("overlay_waiting must NOT expose ClearCompletedRect.");
                if (waitLayout.DismissProjectHits.Count != 0)
                    throw new InvalidOperationException("overlay_waiting must NOT expose dismiss '×' buttons.");
            }

            int finishedHeight;
            using (var finBmp = DisposableRender(finishedState, settings, nowUtc, out var finLayout))
            {
                finishedHeight = finBmp.Height;
                if (finLayout.ClearCompletedRect.IsEmpty || finLayout.DismissProjectHits.Count != 1)
                    throw new InvalidOperationException("overlay_finished_idle must expose ClearCompletedRect and 1 dismiss button.");
            }

            var clearedSettings = new AppSettings
            {
                ScalePercent = settings.ScalePercent,
                OpacityPercent = settings.OpacityPercent,
                ShowTokenBreakdown = settings.ShowTokenBreakdown,
                Compact = settings.Compact,
                Hotkey = settings.Hotkey,
                WeekMode = settings.WeekMode,
                DismissedCompletedProjects = new Dictionary<string, DismissedProjectEntry>(StringComparer.OrdinalIgnoreCase)
                {
                    {
                        "demo-done-01",
                        ProjectDismissalFilter.CreateEntry(finishedState.Activity.Projects[0], nowUtc)
                    }
                }
            };
            using (var clearedBmp = DisposableRender(finishedState, clearedSettings, nowUtc, out var clearedLayout))
            {
                if (!clearedLayout.ClearCompletedRect.IsEmpty || clearedLayout.DismissProjectHits.Count != 0)
                    throw new InvalidOperationException("Cleared state must NOT expose ClearCompletedRect or dismiss buttons.");
                if (clearedBmp.Height >= finishedHeight)
                    throw new InvalidOperationException("Cleared state must collapse ACTIVIDAD DE PROYECTOS and shrink window height.");
            }
        }

        private static void ValidateUpdateBannerLayout(
            UsageState demoState,
            UsageState updateState,
            AppSettings settings,
            AppSettings wideSettings,
            AppSettings narrowSettings,
            DateTime nowUtc)
        {
            int withAgyBannerHeight;
            using (var bmp = DisposableRender(updateState, wideSettings, nowUtc, out var layout))
            {
                ValidateRenderSurfaceAndHitboxes(layout, bmp, "update_agy_actionable");
                if (layout.UpdateBannerRect.IsEmpty || layout.UpdateBannerDismissRect.IsEmpty)
                    throw new InvalidOperationException("Actionable agy update must expose UpdateBannerRect and UpdateBannerDismissRect.");
                if (!layout.UpdateBannerRect.Contains(layout.UpdateBannerDismissRect))
                    throw new InvalidOperationException("UpdateBannerDismissRect must lie inside UpdateBannerRect.");
                withAgyBannerHeight = bmp.Height;
            }

            var overlayAndAgyState = BuildDemoState(nowUtc);
            overlayAndAgyState.Updates = new UpdateInfo
            {
                OverlayUpdateAvailable = true,
                LatestOverlayVersion = "1.5.0",
                LocalAgyVersion = "1.5.22",
                LatestAgyVersion = "1.6.7",
                AgyUpdateAvailable = true,
                CheckedUtc = nowUtc
            };
            using (var bmp = DisposableRender(overlayAndAgyState, narrowSettings, nowUtc, out var layout))
            {
                ValidateRenderSurfaceAndHitboxes(layout, bmp, "update_overlay_narrow");
                if (layout.UpdateBannerRect.IsEmpty || layout.UpdateBannerDismissRect.IsEmpty)
                    throw new InvalidOperationException("Actionable overlay update must expose UpdateBannerRect and UpdateBannerDismissRect.");
                if (!layout.UpdateBannerRect.Contains(layout.UpdateBannerDismissRect))
                    throw new InvalidOperationException("Narrow overlay UpdateBannerDismissRect must lie inside UpdateBannerRect.");
            }

            var dismissedOverlaySettings = new AppSettings
            {
                ScalePercent = settings.ScalePercent,
                OverlayWidth = wideSettings.OverlayWidth,
                OpacityPercent = settings.OpacityPercent,
                ShowTokenBreakdown = settings.ShowTokenBreakdown,
                Compact = settings.Compact,
                Hotkey = settings.Hotkey,
                WeekMode = settings.WeekMode,
                DismissedOverlayUpdateVersion = "v1.5.0"
            };
            using (var bmp = DisposableRender(overlayAndAgyState, dismissedOverlaySettings, nowUtc, out var layout))
            {
                ValidateRenderSurfaceAndHitboxes(layout, bmp, "update_overlay_dismissed_agy_fallback");
                if (layout.UpdateBannerRect.IsEmpty || layout.UpdateBannerDismissRect.IsEmpty)
                    throw new InvalidOperationException("Dismissing overlay update must fall back to actionable agy update banner.");
                if (!layout.UpdateBannerRect.Contains(layout.UpdateBannerDismissRect))
                    throw new InvalidOperationException("Fallback agy UpdateBannerDismissRect must lie inside UpdateBannerRect.");
            }

            var dismissedAgySettings = new AppSettings
            {
                ScalePercent = settings.ScalePercent,
                OverlayWidth = wideSettings.OverlayWidth,
                OpacityPercent = settings.OpacityPercent,
                ShowTokenBreakdown = settings.ShowTokenBreakdown,
                Compact = settings.Compact,
                Hotkey = settings.Hotkey,
                WeekMode = settings.WeekMode,
                DismissedAgyUpdateVersion = "v1.6.7"
            };
            using (var bmp = DisposableRender(updateState, dismissedAgySettings, nowUtc, out var layout))
            {
                ValidateRenderSurfaceAndHitboxes(layout, bmp, "update_agy_dismissed");
                if (!layout.UpdateBannerRect.IsEmpty || !layout.UpdateBannerDismissRect.IsEmpty)
                    throw new InvalidOperationException("Dismissed agy update with stale overlay version must hide banner and clear hitboxes.");
                if (bmp.Height >= withAgyBannerHeight)
                    throw new InvalidOperationException("Dismissing update banner must collapse vertical space.");
            }

            using (var bmp = DisposableRender(demoState, settings, nowUtc, out var layout))
            {
                ValidateRenderSurfaceAndHitboxes(layout, bmp, "update_none");
                if (!layout.UpdateBannerRect.IsEmpty || !layout.UpdateBannerDismissRect.IsEmpty)
                    throw new InvalidOperationException("State without updates must leave UpdateBannerRect and UpdateBannerDismissRect empty.");
            }

            var newerOnlyState = BuildDemoState(nowUtc);
            newerOnlyState.Updates = new UpdateInfo
            {
                LocalAgyVersion = "1.6.8",
                LatestAgyVersion = "1.6.8",
                NewerAgyThanTested = true,
                CheckedUtc = nowUtc
            };
            using (var bmp = DisposableRender(newerOnlyState, settings, nowUtc, out var layout))
            {
                ValidateRenderSurfaceAndHitboxes(layout, bmp, "update_newer_only");
                if (!layout.UpdateBannerRect.IsEmpty || !layout.UpdateBannerDismissRect.IsEmpty)
                    throw new InvalidOperationException("Non-actionable NewerAgyThanTested state must keep banner hidden.");
            }
        }

        private static Bitmap DisposableRender(UsageState state, AppSettings settings, DateTime nowUtc, out OverlayRenderResult layout)
        {
            layout = OverlayRenderer.RenderWithLayout(state, settings, nowUtc, 1f);
            return layout.Bitmap;
        }

        private static int RenderDpiVariantAndValidate(
            UsageState state,
            AppSettings settings,
            DateTime nowUtc,
            float dpiScale,
            string path,
            string label)
        {
            var layout = OverlayRenderer.RenderWithLayout(state, settings, nowUtc, dpiScale);
            using (var bmp = layout.Bitmap)
            {
                ValidateRenderSurfaceAndHitboxes(layout, bmp, label);
                bmp.Save(path, ImageFormat.Png);
                return bmp.Width;
            }
        }

        private static void ValidateLayoutAtDpi(
            UsageState state,
            AppSettings settings,
            DateTime nowUtc,
            float dpiScale,
            string label)
        {
            var layout = OverlayRenderer.RenderWithLayout(state, settings, nowUtc, dpiScale);
            using (var bmp = layout.Bitmap)
            {
                ValidateRenderSurfaceAndHitboxes(layout, bmp, label);
            }
        }

        private static void ValidateRenderSurfaceAndHitboxes(OverlayRenderResult layout, Bitmap bmp, string label)
        {
            if (bmp == null)
                throw new InvalidOperationException(label + " returned a null bitmap.");
            if (bmp.PixelFormat != PixelFormat.Format32bppPArgb)
                throw new InvalidOperationException(label + " unexpected PixelFormat: " + bmp.PixelFormat);
            if (Math.Abs(bmp.HorizontalResolution - 96f) > 0.01f || Math.Abs(bmp.VerticalResolution - 96f) > 0.01f)
                throw new InvalidOperationException(label + " unexpected DPI resolution: " + bmp.HorizontalResolution + "x" + bmp.VerticalResolution);

            EnsureEmptyOrInside(layout.HeaderRect, bmp.Width, bmp.Height, label + ".HeaderRect");
            EnsureEmptyOrInside(layout.MinimizeRect, bmp.Width, bmp.Height, label + ".MinimizeRect");
            EnsureEmptyOrInside(layout.CloseRect, bmp.Width, bmp.Height, label + ".CloseRect");
            EnsureEmptyOrInside(layout.UpdateBannerRect, bmp.Width, bmp.Height, label + ".UpdateBannerRect");
            EnsureEmptyOrInside(layout.UpdateBannerDismissRect, bmp.Width, bmp.Height, label + ".UpdateBannerDismissRect");
            if (!layout.UpdateBannerDismissRect.IsEmpty && (layout.UpdateBannerRect.IsEmpty || !layout.UpdateBannerRect.Contains(layout.UpdateBannerDismissRect)))
                throw new InvalidOperationException(label + ".UpdateBannerDismissRect must be contained inside UpdateBannerRect.");
            EnsureEmptyOrInside(layout.ResizeGripRect, bmp.Width, bmp.Height, label + ".ResizeGripRect");
            EnsureEmptyOrInside(layout.ClearCompletedRect, bmp.Width, bmp.Height, label + ".ClearCompletedRect");

            if (layout.DismissProjectHits != null)
            {
                for (int i = 0; i < layout.DismissProjectHits.Count; i++)
                {
                    var hit = layout.DismissProjectHits[i];
                    if (hit != null)
                    {
                        EnsureEmptyOrInside(hit.Rect, bmp.Width, bmp.Height, label + ".DismissProjectHits[" + i + "]");
                    }
                }
            }
        }

        private static void EnsureEmptyOrInside(Rectangle rect, int width, int height, string name)
        {
            if (rect.IsEmpty) return;
            EnsureRectInside(rect, width, height, name);
        }

        private static void EnsureRectInside(Rectangle rect, int width, int height, string name)
        {
            if (rect.Width <= 0 || rect.Height <= 0 || rect.Left < 0 || rect.Top < 0 || rect.Right > width || rect.Bottom > height)
                throw new InvalidOperationException(name + " out of bounds: " + rect + " vs " + width + "x" + height);
        }

        private static UsageState BuildWaitingState(DateTime nowUtc)
        {
            var baseState = BuildDemoState(nowUtc);
            baseState.UpdatedUtc = nowUtc.AddSeconds(-28);
            baseState.QuotaRefreshing = false;
            baseState.Activity = new ActivityReport
            {
                ScannedUtc = nowUtc,
                RunningCount = 0,
                Projects = new List<ProjectActivity>
                {
                    new ProjectActivity
                    {
                        SessionId = "wait-root-01",
                        ProjectName = "Antigravity App",
                        TaskTitle = "Esperando confirmación del usuario",
                        CurrentAction = "Esperando tu respuesta o aprobación",
                        Client = "App",
                        ModelDisplay = "Claude Opus 5.5",
                        Status = ProjectActivityStatus.Waiting,
                        CompletedSteps = 4,
                        TotalSteps = 6,
                        StepCount = 15,
                        SessionTokens = 415_000,
                        LastActivityUtc = nowUtc.AddSeconds(-28),
                        Agents = new List<AgentActivity>
                        {
                            new AgentActivity
                            {
                                SessionId = "wait-root-01",
                                IsSubagent = false,
                                Label = "Arquitecto Núcleo",
                                Status = ProjectActivityStatus.Waiting,
                                ModelDisplay = "Claude Opus 5.5",
                                TierDisplay = "",
                                LastActivityUtc = nowUtc.AddSeconds(-28),
                            },
                            new AgentActivity
                            {
                                SessionId = "deadbeef-0001-0002-0003-000000000001",
                                ParentSessionId = "wait-root-01",
                                IsSubagent = true,
                                Label = "",
                                Status = ProjectActivityStatus.Completed,
                                ModelDisplay = "Gemini Helium",
                                TierDisplay = "Low",
                                LastActivityUtc = nowUtc.AddSeconds(-40),
                            }
                        }
                    }
                }
            };
            return baseState;
        }

        private static void RenderToFile(UsageState state, AppSettings settings, DateTime nowUtc, string path)
        {
            using (var bmp = OverlayRenderer.Render(state, settings, nowUtc, 1f))
            {
                // Save directly with transparent rounded corners (full 32bpp ARGB PNG)
                bmp.Save(path, ImageFormat.Png);
            }
        }

        private static UsageState BuildDemoState(DateTime nowUtc)
        {
            var models = new List<ModelTokenTotals>
            {
                new ModelTokenTotals
                {
                    Model = "gemini-3.7-flash-high",
                    DisplayName = "Gemini 3.7 Flash (High)",
                    Family = ModelFamily.Gemini,
                    InputTokens = 2_450_000,
                    OutputTokens = 680_000,
                    ReasoningTokens = 410_000,
                    CacheReadTokens = 14_120_000,
                    CacheCreationTokens = 740_000,
                    Requests = 312,
                    LastUsedUtc = nowUtc.AddMinutes(-2)
                },
                new ModelTokenTotals
                {
                    Model = "claude-opus-5-5",
                    DisplayName = "Claude Opus 5.5",
                    Family = ModelFamily.Claude,
                    InputTokens = 920_000,
                    OutputTokens = 310_000,
                    ReasoningTokens = 240_000,
                    CacheReadTokens = 4_350_000,
                    CacheCreationTokens = 380_000,
                    Requests = 89,
                    LastUsedUtc = nowUtc.AddMinutes(-19)
                },
                new ModelTokenTotals
                {
                    Model = "gemini-neon",
                    DisplayName = "Gemini Neon",
                    Family = ModelFamily.Gemini,
                    InputTokens = 680_000,
                    OutputTokens = 210_000,
                    ReasoningTokens = 110_000,
                    CacheReadTokens = 2_900_000,
                    CacheCreationTokens = 0,
                    Requests = 54,
                    LastUsedUtc = nowUtc.AddHours(-2)
                },
                new ModelTokenTotals
                {
                    Model = "claude-sonnet-4-6",
                    DisplayName = "Claude Sonnet 4.6",
                    Family = ModelFamily.Claude,
                    InputTokens = 410_000,
                    OutputTokens = 165_000,
                    ReasoningTokens = 0,
                    CacheReadTokens = 1_120_000,
                    CacheCreationTokens = 105_000,
                    Requests = 41,
                    LastUsedUtc = nowUtc.AddHours(-5)
                },
                new ModelTokenTotals
                {
                    Model = "gpt-oss-120b",
                    DisplayName = "GPT-OSS 120B",
                    Family = ModelFamily.Gpt,
                    InputTokens = 185_000,
                    OutputTokens = 64_000,
                    ReasoningTokens = 28_000,
                    CacheReadTokens = 123_000,
                    CacheCreationTokens = 0,
                    Requests = 17,
                    LastUsedUtc = nowUtc.AddDays(-1)
                }
            };

            long total = 0;
            foreach (var m in models) total += m.TotalTokens;

            return new UsageState
            {
                UpdatedUtc = nowUtc.AddSeconds(-12),
                QuotaRefreshing = false,
                TokensRefreshing = false,
                Quota = new QuotaSnapshot
                {
                    Status = QuotaStatus.Ok,
                    FetchedUtc = nowUtc.AddSeconds(-12),
                    Groups = new List<QuotaGroup>
                    {
                        new QuotaGroup
                        {
                            Name = "Gemini Models",
                            Family = ModelFamily.Gemini,
                            Buckets = new List<QuotaBucket>
                            {
                                new QuotaBucket
                                {
                                    Id = "gemini-weekly",
                                    Name = "Weekly Limit Remaining",
                                    Window = "weekly",
                                    RemainingFraction = 0.62,
                                    ResetTimeUtc = nowUtc.AddDays(2).AddHours(4).AddMinutes(18)
                                },
                                new QuotaBucket
                                {
                                    Id = "gemini-5h",
                                    Name = "Five Hour Limit Remaining",
                                    Window = "5h",
                                    RemainingFraction = 0.88,
                                    ResetTimeUtc = nowUtc.AddHours(3).AddMinutes(12)
                                }
                            }
                        },
                        new QuotaGroup
                        {
                            Name = "Claude and GPT models",
                            Family = ModelFamily.Claude,
                            Buckets = new List<QuotaBucket>
                            {
                                new QuotaBucket
                                {
                                    Id = "3p-weekly",
                                    Name = "Weekly Limit Remaining",
                                    Window = "weekly",
                                    RemainingFraction = 0.41,
                                    ResetTimeUtc = nowUtc.AddDays(2).AddHours(4).AddMinutes(18)
                                },
                                new QuotaBucket
                                {
                                    Id = "3p-5h",
                                    Name = "Five Hour Limit Remaining",
                                    Window = "5h",
                                    RemainingFraction = 0.97,
                                    ResetTimeUtc = nowUtc.AddHours(4).AddMinutes(42)
                                }
                            }
                        },
                        new QuotaGroup
                        {
                            Name = "Gemini 4 Argon",
                            Family = ModelFamily.Gemini,
                            Buckets = new List<QuotaBucket>
                            {
                                new QuotaBucket
                                {
                                    Id = "gemini-argon-wtu-weekly",
                                    Name = "Gemini 4 Argon Weekly Limit",
                                    Window = "weekly",
                                    RemainingFraction = 0.24,
                                    ResetTimeUtc = nowUtc.AddDays(3).AddHours(11)
                                }
                            }
                        }
                    }
                },
                Tokens = new TokenReport
                {
                    WindowStartUtc = nowUtc.AddDays(-5),
                    WindowEndUtc = nowUtc,
                    Mode = WeekMode.QuotaCycle,
                    ScannedUtc = nowUtc.AddSeconds(-2),
                    TotalTokens = total,
                    TodayTokens = 4_820_000,
                    LastHourTokens = 640_000,
                    Sessions = 24,
                    Requests = 513,
                    DatabasesFound = 18,
                    Models = models
                },
                Activity = new ActivityReport
                {
                    ScannedUtc = nowUtc,
                    RunningCount = 1,
                    Projects = new List<ProjectActivity>
                    {
                        new ProjectActivity
                        {
                            SessionId = "demo-active-01",
                            ProjectName = "AGUsageOverlay",
                            TaskTitle = "Monitor en tiempo real y progreso de tareas",
                            CurrentAction = "Ejecutando pruebas unitarias y QA visual…",
                            Client = "App",
                            ModelDisplay = "Gemini Neon (High)",
                            TierDisplay = "High",
                            Status = ProjectActivityStatus.Running,
                            CompletedSteps = 4,
                            TotalSteps = 6,
                            StepCount = 19,
                            SessionTokens = 285_000,
                            LastActivityUtc = nowUtc.AddSeconds(-2),
                            Agents = new List<AgentActivity>
                            {
                                new AgentActivity
                                {
                                    SessionId = "demo-active-01",
                                    IsSubagent = false,
                                    Label = "Agente principal",
                                    Status = ProjectActivityStatus.Running,
                                    ModelDisplay = "Gemini Neon",
                                    TierDisplay = "High",
                                    LastActivityUtc = nowUtc.AddSeconds(-2),
                                },
                                new AgentActivity
                                {
                                    SessionId = "ae3544ce-0001-0002-0003-000000000099",
                                    ParentSessionId = "demo-active-01",
                                    IsSubagent = true,
                                    Label = "ae3544ce",
                                    Status = ProjectActivityStatus.Running,
                                    ModelDisplay = "Gemini Helium",
                                    TierDisplay = "Low",
                                    LastActivityUtc = nowUtc.AddSeconds(-3),
                                }
                            }
                        },
                        new ProjectActivity
                        {
                            SessionId = "demo-recent-02",
                            ProjectName = "Antigravity App",
                            TaskTitle = "Cálculo de viento CFE y planos A3",
                            CurrentAction = "Tarea completada (5/5) · detenido",
                            Client = "App",
                            ModelDisplay = "Gemini Helium",
                            Status = ProjectActivityStatus.Completed,
                            CompletedSteps = 5,
                            TotalSteps = 5,
                            StepCount = 11,
                            SessionTokens = 112_000,
                            LastActivityUtc = nowUtc.AddMinutes(-6),
                        }
                    }
                }
            };
        }
    }
}
