using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AgUsage.Core;
using Xunit;

namespace AgUsage.Tests
{
    public sealed class ProjectActivityTests
    {
        [Fact]
        public void ParseTaskMarkdown_ExtractsTitleProgressAndActiveStep()
        {
            const string md = @"# Implementar Monitor en Vivo
- [x] Investigar esquema local
- [x] Crear ProjectActivityScanner
- [/] Integrar barras de progreso en UI
- [ ] Ejecutar pruebas en Wine
";
            string title, action;
            int done, total;
            bool inProgress;
            ProjectActivityScanner.ParseTaskMarkdown(md, out title, out action, out done, out total, out inProgress);

            Assert.Equal("Implementar Monitor en Vivo", title);
            Assert.Equal(2, done);
            Assert.Equal(4, total);
            Assert.True(inProgress);
            Assert.Equal("Integrar barras de progreso en UI", action);
        }

        [Fact]
        public void ParseTranscriptTail_ExtractsUpdateStepsAndUpdateFocus()
        {
            string lines =
                "{\"tool\":\"update_steps\",\"args\":{\"steps\":[{\"title\":\"Paso 1\",\"status\":\"done\"},{\"title\":\"Paso 2\",\"status\":\"in_progress\"},{\"title\":\"Paso 3\",\"status\":\"pending\"}]}}\n" +
                "{\"tool\":\"update_focus\",\"args\":{\"focus\":\"Compilando binario Release v1.2.0\"}}\n";

            string focus;
            int done, total;
            bool inProgress;
            ProjectActivityScanner.ParseTranscriptTail(lines, out focus, out done, out total, out inProgress);

            Assert.Equal(1, done);
            Assert.Equal(3, total);
            Assert.True(inProgress);
            Assert.Equal("Compilando binario Release v1.2.0", focus);
        }

        [Fact]
        public void ProjectNameFromUri_ExtractsWindowsAndLinuxFolderName()
        {
            Assert.Equal("AGUsageOverlay", ProjectActivityScanner.ProjectNameFromUri("file:///c%3A/Users/Edu/Projects/AGUsageOverlay"));
            Assert.Equal("Ag-Argus", ProjectActivityScanner.ProjectNameFromUri("file:///h%3A/Personal/Programming/Ag-Argus/"));
            Assert.Equal("my-app", ProjectActivityScanner.ProjectNameFromUri("file:///home/user/my-app"));
        }

        [Fact]
        public void Scanner_DetectsLiveRunningProjectFromDbAndBrainTaskMd()
        {
            using (var tmp = new TempDir())
            {
                string convDir = Path.Combine(tmp.Path, ".gemini", "antigravity", "conversations");
                string brainDir = Path.Combine(tmp.Path, ".gemini", "antigravity", "brain", "sess-live-01");
                Directory.CreateDirectory(convDir);
                Directory.CreateDirectory(brainDir);

                DateTime now = DateTime.UtcNow;
                string dbPath = Path.Combine(convDir, "sess-live-01.db");
                byte[] genBlob = ProtoFixtures.GeneratorBlob(
                    modelLabel: "Gemini Neon",
                    usageBlob: ProtoFixtures.ModelUsage(input: 4000, totalOut: 1200, visibleOut: 900, reasoning: 300, responseId: "r-live-1"),
                    timestampUtc: now);
                using (var db = TestSqliteDb.Open(dbPath, walMode: true))
                {
                    db.InsertGen(1, genBlob);
                }

                File.WriteAllText(Path.Combine(brainDir, "task.md"),
                    "# Crear Dashboard\n- [x] Diseño\n- [/] Compilando módulo core\n- [ ] Pruebas\n");

                var tokenScanner = new TokenScanner(tmp.Path);
                tokenScanner.Scan(now.AddDays(-7), now, WeekMode.Rolling7Days, null);
                var stats = tokenScanner.GetSessionStats();

                var actScanner = new ProjectActivityScanner(tmp.Path, "");
                var report = actScanner.Scan(now, null, stats);

                Assert.Equal(1, report.RunningCount);
                Assert.Single(report.Projects);
                var p = report.Projects[0];
                Assert.True(p.IsRunning);
                Assert.Equal("Crear Dashboard", p.TaskTitle);
                Assert.Equal("Compilando módulo core", p.CurrentAction);
                Assert.Equal(1, p.CompletedSteps);
                Assert.Equal(3, p.TotalSteps);
                Assert.Equal(5200, p.SessionTokens);
                Assert.Equal("Gemini Neon", p.ModelDisplay);
            }
        }

        [Fact]
        public async Task UsageEngine_RealtimePollDetectsLiveUpdatesWithoutErrors()
        {
            using (var tmp = new TempDir())
            {
                string convDir = Path.Combine(tmp.Path, ".gemini", "antigravity", "conversations");
                string brainDir = Path.Combine(tmp.Path, ".gemini", "antigravity", "brain", "sess-rt");
                Directory.CreateDirectory(convDir);
                Directory.CreateDirectory(brainDir);

                DateTime now = DateTime.UtcNow;
                string dbPath = Path.Combine(convDir, "sess-rt.db");
                byte[] blob1 = ProtoFixtures.GeneratorBlob(
                    modelLabel: "Gemini Helium",
                    usageBlob: ProtoFixtures.ModelUsage(input: 1000, totalOut: 200, visibleOut: 200, responseId: "rt-1"),
                    timestampUtc: now);
                using (var db = TestSqliteDb.Open(dbPath, walMode: true))
                {
                    db.InsertGen(1, blob1);
                }

                int quotaFetches = 0;
                var gotInitial = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var gotUpdated = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                var settings = new AppSettings
                {
                    RealtimePollSeconds = 1,
                    QuotaRefreshSeconds = 300,
                };

                using (var engine = new UsageEngine(settings, tmp.Path, ct =>
                {
                    Interlocked.Increment(ref quotaFetches);
                    return Task.FromResult(new QuotaSnapshot { Status = QuotaStatus.Ok, FetchedUtc = DateTime.UtcNow });
                }))
                {
                    engine.StateChanged += st =>
                    {
                        if (st.Tokens.TotalTokens == 1200)
                            gotInitial.TrySetResult(true);
                        if (st.Tokens.TotalTokens == 3200 && st.Activity.RunningCount >= 1 && st.Activity.Projects.Count > 0 && st.Activity.Projects[0].TotalSteps == 2)
                            gotUpdated.TrySetResult(true);
                    };

                    engine.Start();
                    await Task.WhenAny(gotInitial.Task, Task.Delay(4000));
                    Assert.True(gotInitial.Task.IsCompletedSuccessfully);

                    // Simulate a live model turn + task.md progress while engine is running in 1s realtime mode
                    byte[] blob2 = ProtoFixtures.GeneratorBlob(
                        modelLabel: "Gemini Helium",
                        usageBlob: ProtoFixtures.ModelUsage(input: 1500, totalOut: 500, visibleOut: 500, responseId: "rt-2"),
                        timestampUtc: DateTime.UtcNow);
                    using (var db = TestSqliteDb.Open(dbPath, createSchema: false, walMode: true))
                    {
                        db.InsertGen(2, blob2);
                    }
                    File.WriteAllText(Path.Combine(brainDir, "task.md"), "# Build Live\n- [x] Paso A\n- [/] Paso B\n");

                    await Task.WhenAny(gotUpdated.Task, Task.Delay(5000));
                    Assert.True(gotUpdated.Task.IsCompletedSuccessfully);
                    Assert.Equal(3200, engine.Current.Tokens.TotalTokens);
                    Assert.Equal(1, engine.Current.Activity.RunningCount);
                    Assert.Equal("Paso B", engine.Current.Activity.Projects[0].CurrentAction);
                    Assert.True(quotaFetches >= 1);

                    // Now finish the task -> RunningCount must immediately drop to 0 and Status must become Completed!
                    var gotFinished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    engine.StateChanged += st =>
                    {
                        if (st.Activity.RunningCount == 0 &&
                            st.Activity.Projects.Count > 0 &&
                            st.Activity.Projects[0].Status == ProjectActivityStatus.Completed)
                        {
                            gotFinished.TrySetResult(true);
                        }
                    };
                    File.WriteAllText(Path.Combine(brainDir, "task.md"), "# Build Live\n- [x] Paso A\n- [x] Paso B\n");
                    await Task.WhenAny(gotFinished.Task, Task.Delay(4000));
                    Assert.True(gotFinished.Task.IsCompletedSuccessfully);
                    Assert.Equal(0, engine.Current.Activity.RunningCount);
                    Assert.Equal(ProjectActivityStatus.Completed, engine.Current.Activity.Projects[0].Status);
                    Assert.Contains("detenido", engine.Current.Activity.Projects[0].CurrentAction, StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        [Fact]
        public void TaskMarkdown_AllStepsChecked_IsImmediatelyCompletedNotRunning()
        {
            using (var tmp = new TempDir())
            {
                string brainDir = Path.Combine(tmp.Path, ".gemini", "antigravity", "brain", "sess-done-now");
                Directory.CreateDirectory(brainDir);
                File.WriteAllText(Path.Combine(brainDir, "task.md"),
                    "# Tarea Terminada\n- [x] Paso 1\n- [x] Paso 2\n- [x] Paso 3\n");

                var scanner = new ProjectActivityScanner(tmp.Path, "");
                var report = scanner.Scan(DateTime.UtcNow, null, null);

                Assert.Equal(0, report.RunningCount);
                Assert.Single(report.Projects);
                Assert.Equal(ProjectActivityStatus.Completed, report.Projects[0].Status);
                Assert.False(report.Projects[0].IsRunning);
                Assert.Equal(3, report.Projects[0].CompletedSteps);
                Assert.Equal(3, report.Projects[0].TotalSteps);
            }
        }

        [Fact]
        public void TranscriptTail_FinalAssistantResponse_TransitionsImmediatelyToCompleted()
        {
            using (var tmp = new TempDir())
            {
                string logsDir = Path.Combine(tmp.Path, ".gemini", "antigravity", "brain", "sess-tr-end", ".system_generated", "logs");
                Directory.CreateDirectory(logsDir);
                string trPath = Path.Combine(logsDir, "transcript.jsonl");

                // While running: last line is update_focus
                File.WriteAllText(trPath,
                    "{\"tool\":\"update_focus\",\"focus\":\"Editando módulo de red\",\"cwd\":\"C:\\\\Dev\\\\MiProyecto\"}\n");

                var scanner = new ProjectActivityScanner(tmp.Path, "");
                var r1 = scanner.Scan(DateTime.UtcNow, null, null);
                Assert.Equal(1, r1.RunningCount);
                Assert.Equal(ProjectActivityStatus.Running, r1.Projects[0].Status);
                Assert.Equal("MiProyecto", r1.Projects[0].ProjectName);

                // Agent finishes turn and sends final assistant message without tool calls
                File.AppendAllText(trPath,
                    "{\"role\":\"assistant\",\"finishReason\":\"STOP\",\"content\":\"Listo, cambios aplicados.\"}\n");

                var r2 = scanner.Scan(DateTime.UtcNow, null, null);
                Assert.Equal(0, r2.RunningCount);
                Assert.Equal(ProjectActivityStatus.Completed, r2.Projects[0].Status);
                Assert.False(r2.Projects[0].IsRunning);
            }
        }

        [Fact]
        public void TranscriptTail_AskQuestion_TransitionsToWaiting()
        {
            string tail =
                "{\"tool\":\"update_focus\",\"focus\":\"Revisando opciones\"}\n" +
                "{\"tool\":\"ask_question\",\"question\":\"¿Continuamos?\"}\n";

            string focus;
            int done, total;
            bool inProg, turnEnded, waiting;
            ProjectActivityScanner.ParseTranscriptTail(tail, out focus, out done, out total, out inProg, out turnEnded, out waiting);

            Assert.True(turnEnded);
            Assert.True(waiting);
        }

        [Fact]
        public void SqliteStepsStatus_RunningDoneTerminalAndWaiting_DetectedAccurately()
        {
            using (var tmp = new TempDir())
            {
                string convDir = Path.Combine(tmp.Path, ".gemini", "antigravity", "conversations");
                Directory.CreateDirectory(convDir);
                string dbPath = Path.Combine(convDir, "sess-cortex-status.db");

                // Create Antigravity 2.0 style steps table with status + step_payload columns
                using (var conn = TestSqliteDb.Open(dbPath, createSchema: false, walMode: true))
                {
                    conn.Exec("CREATE TABLE steps (idx INTEGER PRIMARY KEY, status INTEGER, step_payload BLOB);");
                    conn.Exec("INSERT INTO steps (idx, status, step_payload) VALUES (1, 2, X'2002');");
                }

                var scanner = new ProjectActivityScanner(tmp.Path, "");
                DateTime now = DateTime.UtcNow;

                // status=2 (CORTEX_STEP_STATUS_RUNNING) -> Running
                var r1 = scanner.Scan(now, null, null);
                Assert.Equal(1, r1.RunningCount);
                Assert.Equal(ProjectActivityStatus.Running, r1.Projects[0].Status);

                // Update latest step to status=9 (CORTEX_STEP_STATUS_WAITING) -> immediate Waiting (0 running)
                using (var conn = TestSqliteDb.Open(dbPath, createSchema: false, walMode: true))
                {
                    conn.Exec("INSERT INTO steps (idx, status, step_payload) VALUES (2, 9, X'2009');");
                }
                var r2 = scanner.Scan(DateTime.UtcNow, null, null);
                Assert.Equal(0, r2.RunningCount);
                Assert.Equal(ProjectActivityStatus.Waiting, r2.Projects[0].Status);

                // Update latest step to status=3 (CORTEX_STEP_STATUS_DONE, no tool call = final response) -> immediate Completed (0s lag!)
                using (var conn = TestSqliteDb.Open(dbPath, createSchema: false, walMode: true))
                {
                    conn.Exec("INSERT INTO steps (idx, status, step_payload) VALUES (3, 3, X'2003');");
                }
                var r3 = scanner.Scan(DateTime.UtcNow, null, null);
                Assert.Equal(0, r3.RunningCount);
                Assert.Equal(ProjectActivityStatus.Completed, r3.Projects[0].Status);
                Assert.False(r3.Projects[0].IsRunning);
            }
        }

        [Fact]
        public void FallbackRecency_StopsAfter12SecondsWithoutActiveGerund()
        {
            using (var tmp = new TempDir())
            {
                string brainDir = Path.Combine(tmp.Path, ".gemini", "antigravity", "brain", "sess-stale");
                Directory.CreateDirectory(brainDir);
                string taskPath = Path.Combine(brainDir, "task.md");
                File.WriteAllText(taskPath, "# Proyecto Antiguo\n- [x] Paso 1\n- [/] Analizando código…\n");

                DateTime oldTime = DateTime.UtcNow.AddSeconds(-20);
                File.SetLastWriteTimeUtc(taskPath, oldTime);

                var scanner = new ProjectActivityScanner(tmp.Path, "");
                var report = scanner.Scan(DateTime.UtcNow, null, null);

                Assert.Equal(0, report.RunningCount);
                Assert.Single(report.Projects);
                Assert.Equal(ProjectActivityStatus.Recent, report.Projects[0].Status);
                Assert.DoesNotContain("Analizando", report.Projects[0].CurrentAction);
                Assert.Contains("Detenido", report.Projects[0].CurrentAction);
            }
        }
    }
}
