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
                LatestAgyVersion = "1.5.30",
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

            var selftestTxt = Path.Combine(outDir, "selftest.txt");
            File.WriteAllText(selftestTxt, "OK\n");
            return 0;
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
                            ModelDisplay = "Gemini Neon",
                            Status = ProjectActivityStatus.Running,
                            CompletedSteps = 4,
                            TotalSteps = 6,
                            StepCount = 19,
                            SessionTokens = 285_000,
                            LastActivityUtc = nowUtc.AddSeconds(-2),
                        },
                        new ProjectActivity
                        {
                            SessionId = "demo-recent-02",
                            ProjectName = "Fachada_MTY_SSG",
                            TaskTitle = "Cálculo de viento CFE y planos A3",
                            CurrentAction = "Tarea completada (5/5) · detenido",
                            Client = "CLI",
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
