using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AgUsage.Core;
using Xunit;

namespace AgUsage.Tests
{
    public sealed class Phase26DismissalAndRealtimeTests
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        [Fact]
        public void ResidualDbWalWrite_OnCompletedSession_DoesNotResetLastActivityUtc()
        {
            using (var tmp = new TempDir())
            {
                string convDir = Path.Combine(tmp.Path, ".gemini", "antigravity", "conversations");
                string logsDir = Path.Combine(tmp.Path, ".gemini", "antigravity", "brain", "sess-residual", ".system_generated", "logs");
                Directory.CreateDirectory(convDir);
                Directory.CreateDirectory(logsDir);

                string dbPath = Path.Combine(convDir, "sess-residual.db");
                string walPath = dbPath + "-wal";
                string taskPath = Path.Combine(tmp.Path, ".gemini", "antigravity", "brain", "sess-residual", "task.md");
                string trPath = Path.Combine(logsDir, "transcript.jsonl");

                using (var conn = TestSqliteDb.Open(dbPath, createSchema: false, walMode: true))
                {
                    conn.Exec("CREATE TABLE steps (idx INTEGER PRIMARY KEY, status INTEGER, step_payload BLOB);");
                    conn.Exec("CREATE TABLE meta (k TEXT PRIMARY KEY, v TEXT);");
                    conn.Exec("INSERT INTO steps (idx, status, step_payload) VALUES (1, 3, X'2003');");
                    conn.Exec("PRAGMA wal_checkpoint(TRUNCATE);");
                }

                File.WriteAllText(taskPath, "# Tarea Lista\n- [x] Paso 1\n- [x] Paso 2\n", Utf8NoBom);
                File.WriteAllText(trPath, "{\"step_index\":1,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",\"content\":\"Finalizado.\"}\n", Utf8NoBom);

                DateTime now = DateTime.UtcNow;
                DateTime oldCompletedUtc = now.AddMinutes(-5);
                File.SetLastWriteTimeUtc(dbPath, oldCompletedUtc);
                if (File.Exists(walPath)) File.SetLastWriteTimeUtc(walPath, oldCompletedUtc);
                File.SetLastWriteTimeUtc(taskPath, oldCompletedUtc);
                File.SetLastWriteTimeUtc(trPath, oldCompletedUtc);

                var scanner = new ProjectActivityScanner(tmp.Path, "");
                var r1 = scanner.Scan(now, null, null);
                Assert.Single(r1.Projects);
                Assert.Equal(ProjectActivityStatus.Completed, r1.Projects[0].Status);
                DateTime initialLastAct = r1.Projects[0].LastActivityUtc;
                Assert.True((now - initialLastAct).TotalSeconds >= 295);

                // Simulate residual DB/WAL write with NO progress, NO transcript change, and NO return to Running/Waiting
                using (var conn = TestSqliteDb.Open(dbPath, createSchema: false, walMode: true))
                {
                    conn.Exec("PRAGMA wal_autocheckpoint=0;");
                    conn.Exec("INSERT OR REPLACE INTO meta (k, v) VALUES ('touch', 'residual-wal-write');");
                }
                File.SetLastWriteTimeUtc(dbPath, now);
                if (File.Exists(walPath)) File.SetLastWriteTimeUtc(walPath, now);

                var r2 = scanner.Scan(now, null, null);
                Assert.Single(r2.Projects);
                Assert.Equal(ProjectActivityStatus.Completed, r2.Projects[0].Status);
                Assert.Equal(initialLastAct, r2.Projects[0].LastActivityUtc);
                Assert.True((now - r2.Projects[0].LastActivityUtc).TotalSeconds >= 295);
            }
        }

        [Fact]
        public void ResidualDbWalWrite_OnAgedCompletedSession_DoesNotResurrectAsRecent()
        {
            using (var tmp = new TempDir())
            {
                string convDir = Path.Combine(tmp.Path, ".gemini", "antigravity", "conversations");
                Directory.CreateDirectory(convDir);
                string dbPath = Path.Combine(convDir, "sess-aged.db");

                using (var conn = TestSqliteDb.Open(dbPath, createSchema: false, walMode: true))
                {
                    conn.Exec("CREATE TABLE steps (idx INTEGER PRIMARY KEY, status INTEGER, step_payload BLOB);");
                    conn.Exec("CREATE TABLE meta (k TEXT PRIMARY KEY, v TEXT);");
                    conn.Exec("INSERT INTO steps (idx, status, step_payload) VALUES (1, 3, X'2003');");
                }

                DateTime t0 = DateTime.UtcNow.AddMinutes(-15);
                File.SetLastWriteTimeUtc(dbPath, t0);
                if (File.Exists(dbPath + "-wal")) File.SetLastWriteTimeUtc(dbPath + "-wal", t0);

                var scanner = new ProjectActivityScanner(tmp.Path, "");
                DateTime now = DateTime.UtcNow;

                var r1 = scanner.Scan(now, null, null);
                Assert.Single(r1.Projects);
                Assert.Equal(ProjectActivityStatus.Idle, r1.Projects[0].Status);

                // Residual WAL write on already-completed session older than 10 minutes
                using (var conn = TestSqliteDb.Open(dbPath, createSchema: false, walMode: true))
                {
                    conn.Exec("PRAGMA wal_autocheckpoint=0;");
                    conn.Exec("INSERT OR REPLACE INTO meta (k, v) VALUES ('vacuum_hint', '1');");
                }
                File.SetLastWriteTimeUtc(dbPath, now);
                if (File.Exists(dbPath + "-wal")) File.SetLastWriteTimeUtc(dbPath + "-wal", now);

                var r2 = scanner.Scan(now, null, null);
                Assert.Single(r2.Projects);
                Assert.Equal(ProjectActivityStatus.Idle, r2.Projects[0].Status);
                Assert.True((now - r2.Projects[0].LastActivityUtc).TotalMinutes >= 14);
            }
        }

        [Fact]
        public void CompletedSession_RealProgressOrReturnToRunning_UpdatesLastActivityUtc()
        {
            using (var tmp = new TempDir())
            {
                string convDir = Path.Combine(tmp.Path, ".gemini", "antigravity", "conversations");
                string brainDir = Path.Combine(tmp.Path, ".gemini", "antigravity", "brain", "sess-real-progress");
                string logsDir = Path.Combine(brainDir, ".system_generated", "logs");
                Directory.CreateDirectory(convDir);
                Directory.CreateDirectory(logsDir);

                string dbPath = Path.Combine(convDir, "sess-real-progress.db");
                string taskPath = Path.Combine(brainDir, "task.md");
                string trPath = Path.Combine(logsDir, "transcript.jsonl");

                using (var conn = TestSqliteDb.Open(dbPath, createSchema: false, walMode: true))
                {
                    conn.Exec("CREATE TABLE steps (idx INTEGER PRIMARY KEY, status INTEGER, step_payload BLOB);");
                    conn.Exec("INSERT INTO steps (idx, status, step_payload) VALUES (1, 3, X'2003');");
                }
                File.WriteAllText(taskPath, "# Flujo\n- [x] Paso 1\n- [x] Paso 2\n", Utf8NoBom);
                File.WriteAllText(trPath, "{\"step_index\":1,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",\"content\":\"Listo\"}\n", Utf8NoBom);

                DateTime now = DateTime.UtcNow;
                DateTime t0 = now.AddMinutes(-5);
                File.SetLastWriteTimeUtc(dbPath, t0);
                if (File.Exists(dbPath + "-wal")) File.SetLastWriteTimeUtc(dbPath + "-wal", t0);
                File.SetLastWriteTimeUtc(taskPath, t0);
                File.SetLastWriteTimeUtc(trPath, t0);

                var scanner = new ProjectActivityScanner(tmp.Path, "");
                var r1 = scanner.Scan(now, null, null);
                Assert.Equal(ProjectActivityStatus.Completed, r1.Projects[0].Status);
                Assert.True((now - r1.Projects[0].LastActivityUtc).TotalSeconds >= 295);

                // Return to Running via DB status=2 -> LastActivityUtc MUST jump to now
                using (var conn = TestSqliteDb.Open(dbPath, createSchema: false, walMode: true))
                {
                    conn.Exec("INSERT INTO steps (idx, status, step_payload) VALUES (2, 2, X'2002');");
                }
                var r2 = scanner.Scan(now, null, null);
                Assert.Equal(ProjectActivityStatus.Running, r2.Projects[0].Status);
                Assert.True((now - r2.Projects[0].LastActivityUtc).TotalSeconds <= 5);

                // Complete again, then add real progress in task.md (2/2 -> 2/3)
                using (var conn = TestSqliteDb.Open(dbPath, createSchema: false, walMode: true))
                {
                    conn.Exec("INSERT INTO steps (idx, status, step_payload) VALUES (3, 3, X'2003');");
                }
                var t1 = now.AddSeconds(10);
                var r3 = scanner.Scan(t1, null, null);
                Assert.Equal(ProjectActivityStatus.Completed, r3.Projects[0].Status);

                File.WriteAllText(taskPath, "# Flujo\n- [x] Paso 1\n- [x] Paso 2\n- [ ] Paso 3\n", Utf8NoBom);
                var t2 = now.AddSeconds(90);
                var r4 = scanner.Scan(t2, null, null);
                Assert.Equal(3, r4.Projects[0].TotalSteps);
                Assert.Equal(t2, r4.Projects[0].LastActivityUtc);
            }
        }

        [Fact]
        public void DismissalFilter_IndividualAndGlobalClear_IncludingOverflowProjects()
        {
            DateTime now = DateTime.UtcNow;
            var raw = new ActivityReport
            {
                ScannedUtc = now,
                RunningCount = 1,
                Projects = new List<ProjectActivity>
                {
                    new ProjectActivity { SessionId = "run-1", Status = ProjectActivityStatus.Running, LastActivityUtc = now },
                    new ProjectActivity { SessionId = "wait-1", Status = ProjectActivityStatus.Waiting, LastActivityUtc = now.AddSeconds(-5) },
                    new ProjectActivity { SessionId = "done-1", Status = ProjectActivityStatus.Completed, CompletedSteps = 3, TotalSteps = 3, LastActivityUtc = now.AddSeconds(-10) },
                    new ProjectActivity { SessionId = "done-2", Status = ProjectActivityStatus.Completed, CompletedSteps = 5, TotalSteps = 5, LastActivityUtc = now.AddSeconds(-20) },
                    // Hidden beyond MaxVisibleProjects=2 ("+N proyectos más")
                    new ProjectActivity { SessionId = "done-hidden-3", Status = ProjectActivityStatus.Completed, CompletedSteps = 2, TotalSteps = 2, LastActivityUtc = now.AddSeconds(-30) },
                    new ProjectActivity { SessionId = "done-hidden-4", Status = ProjectActivityStatus.Completed, CompletedSteps = 0, TotalSteps = 0, LastActivityUtc = now.AddSeconds(-40) },
                }
            };

            // Individual dismiss of done-1
            var dismissed = new Dictionary<string, DismissedProjectEntry>(StringComparer.OrdinalIgnoreCase)
            {
                { "done-1", ProjectDismissalFilter.CreateEntry(raw.Projects[2], now) }
            };
            List<string> removed;
            var afterOne = ProjectDismissalFilter.ApplyFilter(raw, dismissed, out removed);
            Assert.Null(removed);
            Assert.Equal(5, afterOne.Projects.Count);
            Assert.DoesNotContain(afterOne.Projects, p => p.SessionId == "done-1");
            Assert.Equal(3, ProjectDismissalFilter.CountCompleted(afterOne));
            Assert.Equal(1, afterOne.RunningCount);

            // Global clear of all Completed (including hidden overflow projects)
            foreach (var p in raw.Projects.Where(x => x.Status == ProjectActivityStatus.Completed))
            {
                dismissed[p.SessionId] = ProjectDismissalFilter.CreateEntry(p, now);
            }
            var afterAll = ProjectDismissalFilter.ApplyFilter(raw, dismissed, out removed);
            Assert.Null(removed);
            Assert.Equal(2, afterAll.Projects.Count);
            Assert.Equal(0, ProjectDismissalFilter.CountCompleted(afterAll));
            Assert.Contains(afterAll.Projects, p => p.SessionId == "run-1");
            Assert.Contains(afterAll.Projects, p => p.SessionId == "wait-1");
        }

        [Fact]
        public void DismissalFilter_AutoReappears_WhenReturningToRunningWaitingOrNewProgress()
        {
            DateTime now = DateTime.UtcNow;
            var completed = new ProjectActivity
            {
                SessionId = "sess-reappear",
                Status = ProjectActivityStatus.Completed,
                CompletedSteps = 4,
                TotalSteps = 4,
                StepCount = 12,
                LastActivityUtc = now.AddMinutes(-2),
            };
            var dismissed = new Dictionary<string, DismissedProjectEntry>(StringComparer.OrdinalIgnoreCase)
            {
                { completed.SessionId, ProjectDismissalFilter.CreateEntry(completed, now) }
            };

            // Still completed with identical signature -> stays hidden
            List<string> removed;
            var hidden = ProjectDismissalFilter.ApplyFilter(new ActivityReport { Projects = new List<ProjectActivity> { completed } }, dismissed, out removed);
            Assert.Empty(hidden.Projects);
            Assert.Null(removed);

            // 1) Returns to Running -> reappears immediately and is marked for removal
            var backRunning = new ProjectActivity
            {
                SessionId = "sess-reappear",
                Status = ProjectActivityStatus.Running,
                CompletedSteps = 4,
                TotalSteps = 4,
                StepCount = 12,
                LastActivityUtc = now.AddMinutes(-2),
            };
            var rRun = ProjectDismissalFilter.ApplyFilter(new ActivityReport { Projects = new List<ProjectActivity> { backRunning } }, dismissed, out removed);
            Assert.Single(rRun.Projects);
            Assert.Equal(1, rRun.RunningCount);
            Assert.Contains("sess-reappear", removed);

            // 2) Returns to Waiting -> reappears immediately
            var backWaiting = new ProjectActivity
            {
                SessionId = "sess-reappear",
                Status = ProjectActivityStatus.Waiting,
                CompletedSteps = 4,
                TotalSteps = 4,
                StepCount = 12,
                LastActivityUtc = now.AddMinutes(-2),
            };
            var rWait = ProjectDismissalFilter.ApplyFilter(new ActivityReport { Projects = new List<ProjectActivity> { backWaiting } }, dismissed, out removed);
            Assert.Single(rWait.Projects);
            Assert.Contains("sess-reappear", removed);

            // 3) Real progress change (CompletedSteps/TotalSteps) while Completed -> reappears
            var newSteps = new ProjectActivity
            {
                SessionId = "sess-reappear",
                Status = ProjectActivityStatus.Completed,
                CompletedSteps = 5,
                TotalSteps = 5,
                StepCount = 12,
                LastActivityUtc = now.AddMinutes(-2),
            };
            var rProg = ProjectDismissalFilter.ApplyFilter(new ActivityReport { Projects = new List<ProjectActivity> { newSteps } }, dismissed, out removed);
            Assert.Single(rProg.Projects);
            Assert.Contains("sess-reappear", removed);

            // 4) Newer LastActivityUtc while Completed -> reappears
            var newerAct = new ProjectActivity
            {
                SessionId = "sess-reappear",
                Status = ProjectActivityStatus.Completed,
                CompletedSteps = 4,
                TotalSteps = 4,
                StepCount = 12,
                LastActivityUtc = now.AddSeconds(5),
            };
            var rNewer = ProjectDismissalFilter.ApplyFilter(new ActivityReport { Projects = new List<ProjectActivity> { newerAct } }, dismissed, out removed);
            Assert.Single(rNewer.Projects);
            Assert.Contains("sess-reappear", removed);
        }

        [Fact]
        public async Task UsageEngine_DismissAllAndAutoReappear_WorksEndToEnd()
        {
            using (var tmp = new TempDir())
            {
                string brainRoot = Path.Combine(tmp.Path, ".gemini", "antigravity", "brain");
                string dir1 = Path.Combine(brainRoot, "eng-done-1");
                string dir2 = Path.Combine(brainRoot, "eng-done-2");
                string dir3 = Path.Combine(brainRoot, "eng-done-3");
                Directory.CreateDirectory(dir1);
                Directory.CreateDirectory(dir2);
                Directory.CreateDirectory(dir3);

                File.WriteAllText(Path.Combine(dir1, "task.md"), "# D1\n- [x] a\n", Utf8NoBom);
                File.WriteAllText(Path.Combine(dir2, "task.md"), "# D2\n- [x] b\n", Utf8NoBom);
                File.WriteAllText(Path.Combine(dir3, "task.md"), "# D3\n- [x] c\n", Utf8NoBom);

                var gotThree = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var gotReappeared = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                int dismissedEvents = 0;

                var settings = new AppSettings { RealtimePollSeconds = 1, QuotaRefreshSeconds = 300 };
                using (var engine = new UsageEngine(settings, tmp.Path, ct =>
                    Task.FromResult(new QuotaSnapshot { Status = QuotaStatus.Ok, FetchedUtc = DateTime.UtcNow })))
                {
                    engine.DismissedProjectsChanged += () => Interlocked.Increment(ref dismissedEvents);
                    engine.StateChanged += st =>
                    {
                        if (st.Activity != null && st.Activity.Projects.Count == 3)
                            gotThree.TrySetResult(true);
                        if (st.Activity != null && st.Activity.Projects.Any(p => p.SessionId == "eng-done-2" && p.IsRunning))
                            gotReappeared.TrySetResult(true);
                    };

                    engine.Start();
                    await Task.WhenAny(gotThree.Task, Task.Delay(4000));
                    Assert.True(gotThree.Task.IsCompletedSuccessfully);

                    // DismissAllCompleted clears all 3 (including the 3rd behind "+1 proyecto más")
                    int cleared = engine.DismissAllCompleted();
                    Assert.Equal(3, cleared);
                    Assert.Empty(engine.Current.Activity.Projects);
                    Assert.Equal(0, ProjectDismissalFilter.CountCompleted(engine.Current.Activity));
                    Assert.Equal(3, engine.GetDismissedProjectsSnapshot().Count);
                    Assert.Equal(MinimizedIndicatorState.Idle, MinimizedIndicator.ResolveState(engine.Current));
                    Assert.True(dismissedEvents >= 1);

                    // Returning eng-done-2 to Running auto-removes it from dismissed map and shows it again
                    File.WriteAllText(Path.Combine(dir2, "task.md"), "# D2\n- [x] b\n- [/] b2\n", Utf8NoBom);
                    await Task.WhenAny(gotReappeared.Task, Task.Delay(4000));
                    Assert.True(gotReappeared.Task.IsCompletedSuccessfully);
                    Assert.Single(engine.Current.Activity.Projects);
                    Assert.Equal("eng-done-2", engine.Current.Activity.Projects[0].SessionId);
                    Assert.False(engine.GetDismissedProjectsSnapshot().ContainsKey("eng-done-2"));
                }
            }
        }

        [Fact]
        public void SettingsStore_DismissedCompletedProjects_PersistsPrunesAndLoadsLegacyV140()
        {
            using (var tmp = new TempDir())
            {
                string prevDir = SettingsStore.Dir;
                try
                {
                    SettingsStore.Dir = tmp.Path;

                    // 1. Backward compatibility with v1.4.0 settings.json lacking DismissedCompletedProjects
                    File.WriteAllText(Path.Combine(tmp.Path, "settings.json"),
                        "{\"QuotaRefreshSeconds\":30,\"RealtimePollSeconds\":2,\"ScalePercent\":100,\"OpacityPercent\":92,\"Compact\":false}",
                        Utf8NoBom);
                    var legacy = SettingsStore.Load();
                    Assert.NotNull(legacy.DismissedCompletedProjects);
                    Assert.Empty(legacy.DismissedCompletedProjects);

                    // 2. Malformed field fails safely to empty dictionary
                    File.WriteAllText(Path.Combine(tmp.Path, "settings.json"),
                        "{\"DismissedCompletedProjects\":[\"not-a-dict\"]}",
                        Utf8NoBom);
                    var bad = SettingsStore.Load();
                    Assert.NotNull(bad.DismissedCompletedProjects);
                    Assert.Empty(bad.DismissedCompletedProjects);

                    // 3. Persistence round-trip + automatic pruning (> 50 entries and > 24 h)
                    DateTime now = DateTime.UtcNow;
                    var s = new AppSettings();
                    for (int i = 0; i < 60; i++)
                    {
                        s.DismissedCompletedProjects["recent-" + i.ToString("D2")] = new DismissedProjectEntry
                        {
                            DismissedAtUtc = now.AddMinutes(-(60 - i)),
                            LastActivityUtc = now.AddMinutes(-(120 - i)),
                            CompletedSteps = i,
                            TotalSteps = i + 1,
                            StepCount = 10 + i,
                        };
                    }
                    // Add 3 stale entries older than 24 h
                    for (int i = 0; i < 3; i++)
                    {
                        s.DismissedCompletedProjects["expired-" + i] = new DismissedProjectEntry
                        {
                            DismissedAtUtc = now.AddHours(-25 - i),
                            LastActivityUtc = now.AddHours(-26 - i),
                            CompletedSteps = 1,
                            TotalSteps = 1,
                        };
                    }

                    SettingsStore.Save(s);
                    var loaded = SettingsStore.Load();
                    Assert.Equal(ProjectDismissalFilter.MaxEntries, loaded.DismissedCompletedProjects.Count);
                    Assert.False(loaded.DismissedCompletedProjects.ContainsKey("expired-0"));
                    Assert.False(loaded.DismissedCompletedProjects.ContainsKey("recent-00"));
                    Assert.False(loaded.DismissedCompletedProjects.ContainsKey("recent-09"));
                    Assert.True(loaded.DismissedCompletedProjects.ContainsKey("recent-10"));
                    Assert.True(loaded.DismissedCompletedProjects.ContainsKey("recent-59"));

                    var newest = loaded.DismissedCompletedProjects["recent-59"];
                    Assert.Equal(59, newest.CompletedSteps);
                    Assert.Equal(60, newest.TotalSteps);
                    Assert.Equal(69, newest.StepCount);
                    Assert.Equal(s.DismissedCompletedProjects["recent-59"].LastActivityUtc, newest.LastActivityUtc);
                }
                finally
                {
                    SettingsStore.Dir = prevDir;
                }
            }
        }
    }
}
