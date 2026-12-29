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

        [Fact]
        public void RealTranscriptFormat_Transitions_RunningWaitingCompletedStopped_AndPreservesHeaderOver128Kb()
        {
            using (var tmp = new TempDir())
            {
                string logsDir = Path.Combine(tmp.Path, ".gemini", "antigravity", "brain", "sess-real-tr", ".system_generated", "logs");
                Directory.CreateDirectory(logsDir);
                string trPath = Path.Combine(logsDir, "transcript.jsonl");

                // Header line with workspaceUris and sender=<parentUuid> (will be pushed > 300 KB before tail)
                var sb = new System.Text.StringBuilder(360 * 1024);
                sb.Append("{\"step_index\":0,\"source\":\"SYSTEM\",\"type\":\"SYSTEM_MESSAGE\",\"status\":\"DONE\",")
                  .Append("\"workspaceUris\":[\"file:///c%3A/Dev/ProyectoGrande\"],")
                  .Append("\"content\":\"sender=ae3544ce-5144-494e-9f46-fad0aeac1c9b inicio\"}\n");

                // Pad with > 300 KB (> 128 KB and > 256 KB TranscriptTailBytes) including multi-byte UTF-8 chars
                string fillerChunk = new string('x', 900) + "óñé…";
                int step = 1;
                while (sb.Length < 320 * 1024)
                {
                    sb.Append("{\"step_index\":").Append(step++)
                      .Append(",\"source\":\"MODEL\",\"type\":\"GENERIC\",\"status\":\"DONE\",\"content\":\"")
                      .Append(fillerChunk).Append("\"}\n");
                }

                // Active PLANNER_RESPONSE with step-level status:"DONE" AND tool_calls (must stay Running!)
                sb.Append("{\"step_index\":").Append(step++)
                  .Append(",\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",")
                  .Append("\"model\":\"gemini-helium-tiered-xhigh\",")
                  .Append("\"tool_calls\":[{\"name\":\"update_focus\",\"args\":{\"focus\":\"\\\"Ejecutando pruebas Fase 1…\\\"\"}}]}\n");

                File.WriteAllText(trPath, sb.ToString(), System.Text.Encoding.UTF8);

                var scanner = new ProjectActivityScanner(tmp.Path, "");
                DateTime now = DateTime.UtcNow;

                // 1) Running (with workspaceUris preserved from header past 256 KB tail)
                var rRun = scanner.Scan(now, null, null);
                Assert.Equal(1, rRun.RunningCount);
                Assert.Single(rRun.Projects);
                Assert.Equal(ProjectActivityStatus.Running, rRun.Projects[0].Status);
                Assert.Equal("ProyectoGrande", rRun.Projects[0].ProjectName);
                Assert.Equal("Ejecutando pruebas Fase 1…", rRun.Projects[0].CurrentAction);
                Assert.DoesNotContain("\uFFFD", rRun.Projects[0].CurrentAction);
                Assert.Contains("Gemini Helium", rRun.Projects[0].ModelDisplay);

                // Intermediate GENERIC (DONE and ERROR), SYSTEM_MESSAGE, USER_INPUT must NEVER mark Completed!
                File.AppendAllText(trPath,
                    "{\"step_index\":" + step++ + ",\"source\":\"MODEL\",\"type\":\"GENERIC\",\"status\":\"DONE\",\"content\":\"ok\"}\n");
                var rGenDone = scanner.Scan(DateTime.UtcNow, null, null);
                Assert.Equal(ProjectActivityStatus.Running, rGenDone.Projects[0].Status);
                Assert.Equal("ProyectoGrande", rGenDone.Projects[0].ProjectName);

                File.AppendAllText(trPath,
                    "{\"step_index\":" + step++ + ",\"source\":\"MODEL\",\"type\":\"GENERIC\",\"status\":\"ERROR\",\"error\":\"timeout\"}\n");
                var rGenErr = scanner.Scan(DateTime.UtcNow, null, null);
                Assert.Equal(ProjectActivityStatus.Running, rGenErr.Projects[0].Status);

                File.AppendAllText(trPath,
                    "{\"step_index\":" + step++ + ",\"source\":\"SYSTEM\",\"type\":\"SYSTEM_MESSAGE\",\"status\":\"DONE\",\"content\":\"msg\"}\n");
                var rSys = scanner.Scan(DateTime.UtcNow, null, null);
                Assert.Equal(ProjectActivityStatus.Running, rSys.Projects[0].Status);

                File.AppendAllText(trPath,
                    "{\"step_index\":" + step++ + ",\"source\":\"USER\",\"type\":\"USER_INPUT\",\"status\":\"DONE\",\"content\":\"sigue\"}\n");
                var rUser = scanner.Scan(DateTime.UtcNow, null, null);
                Assert.Equal(ProjectActivityStatus.Running, rUser.Projects[0].Status);

                // 2) Waiting (ask_question tool_call inside PLANNER_RESPONSE)
                File.AppendAllText(trPath,
                    "{\"step_index\":" + step++ + ",\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\"," +
                    "\"model\":\"gemini-helium-tiered-xhigh\"," +
                    "\"tool_calls\":[{\"name\":\"ask_question\",\"args\":{\"question\":\"¿Continuamos?\"}}]}\n");
                var rWait = scanner.Scan(DateTime.UtcNow, null, null);
                Assert.Equal(0, rWait.RunningCount);
                Assert.Equal(ProjectActivityStatus.Waiting, rWait.Projects[0].Status);
                Assert.Equal("ProyectoGrande", rWait.Projects[0].ProjectName);

                // 3) Completed (final PLANNER_RESPONSE without tool_calls, even when prose mentions tool_calls/functionCall)
                File.AppendAllText(trPath,
                    "{\"step_index\":" + step++ + ",\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\"," +
                    "\"model\":\"gemini-helium-tiered-xhigh\"," +
                    "\"content\":\"Listo, revisé tool_calls y functionCall sin errores.\"}\n");
                var rDone = scanner.Scan(DateTime.UtcNow, null, null);
                Assert.Equal(0, rDone.RunningCount);
                Assert.Equal(ProjectActivityStatus.Completed, rDone.Projects[0].Status);
                Assert.False(rDone.Projects[0].IsRunning);
                Assert.Equal("ProyectoGrande", rDone.Projects[0].ProjectName);

                // 4) Stopped (past RecentWindowMinutes)
                var rStopped = scanner.Scan(DateTime.UtcNow.AddMinutes(11), null, null);
                Assert.Equal(0, rStopped.RunningCount);
                Assert.Equal(ProjectActivityStatus.Idle, rStopped.Projects[0].Status);
                Assert.Contains("Detenido", rStopped.Projects[0].CurrentAction);
                Assert.Equal("ProyectoGrande", rStopped.Projects[0].ProjectName);
            }
        }

        [Fact]
        public void ParseTranscriptTail_HandlesRealFormatEdgeCases()
        {
            string focus, ws, model;
            int done, total;
            bool inProg, turnEnded, waiting;

            // PLANNER_RESPONSE with tool_calls and status:DONE must stay active
            string plannerTool =
                "{\"step_index\":1,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\"," +
                "\"model\":\"gemini-4-hydrogen-tiered-high\"," +
                "\"tool_calls\":[{\"name\":\"update_focus\",\"args\":{\"focus\":\"\\\"Compilando núcleo\\\"\"}}]}\n";
            ProjectActivityScanner.ParseTranscriptTail(plannerTool, out focus, out done, out total, out inProg, out turnEnded, out waiting, out ws, out model);
            Assert.False(turnEnded);
            Assert.False(waiting);
            Assert.Equal("Compilando núcleo", focus);
            Assert.Equal("gemini-4-hydrogen-tiered-high", model);

            // PLANNER_RESPONSE with empty tool_calls:[] and prose mentioning tool_calls is terminal
            string plannerEmptyTools =
                "{\"step_index\":2,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\"," +
                "\"tool_calls\":[],\"content\":\"No quedaron tool_calls pendientes.\"}\n";
            ProjectActivityScanner.ParseTranscriptTail(plannerEmptyTools, out focus, out done, out total, out inProg, out turnEnded, out waiting, out ws, out model);
            Assert.True(turnEnded);
            Assert.False(waiting);

            // Intermediate steps with DONE/ERROR are never terminal
            string[] intermediates =
            {
                "{\"step_index\":3,\"source\":\"SYSTEM\",\"type\":\"SYSTEM_MESSAGE\",\"status\":\"DONE\",\"content\":\"hola\"}\n",
                "{\"step_index\":4,\"source\":\"USER\",\"type\":\"USER_INPUT\",\"status\":\"DONE\",\"content\":\"dale\"}\n",
                "{\"step_index\":5,\"source\":\"MODEL\",\"type\":\"GENERIC\",\"status\":\"DONE\",\"content\":\"resultado\"}\n",
                "{\"step_index\":6,\"source\":\"MODEL\",\"type\":\"GENERIC\",\"status\":\"ERROR\",\"error\":\"fallo de herramienta\"}\n",
            };
            for (int i = 0; i < intermediates.Length; i++)
            {
                ProjectActivityScanner.ParseTranscriptTail(intermediates[i], out focus, out done, out total, out inProg, out turnEnded, out waiting, out ws, out model);
                Assert.False(turnEnded);
                Assert.False(waiting);
            }
        }

        [Fact]
        public void BrainCache_DetectsInPlaceTailMutationWhenSizeAndMtimeUnchanged()
        {
            using (var tmp = new TempDir())
            {
                string logsDir = Path.Combine(tmp.Path, ".gemini", "antigravity", "brain", "sess-inplace", ".system_generated", "logs");
                Directory.CreateDirectory(logsDir);
                string trPath = Path.Combine(logsDir, "transcript.jsonl");

                string runningLine = "{\"step_index\":1,\"source\":\"MODEL\",\"type\":\"GENERIC\",\"status\":\"DONE\",\"content\":\"abcdefghij1234567890\"}\n";
                string doneLine = "{\"step_index\":2,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",\"content\":\"ok\"}\n";
                // Pad to identical byte length
                int diff = runningLine.Length - doneLine.Length;
                Assert.True(diff >= 0);
                doneLine = doneLine.Replace("\"ok\"", "\"ok" + new string(' ', diff) + "\"");
                Assert.Equal(System.Text.Encoding.UTF8.GetByteCount(runningLine), System.Text.Encoding.UTF8.GetByteCount(doneLine));

                DateTime fixedTime = DateTime.UtcNow;
                File.WriteAllText(trPath, runningLine, System.Text.Encoding.UTF8);
                File.SetLastWriteTimeUtc(trPath, fixedTime);

                var scanner = new ProjectActivityScanner(tmp.Path, "");
                var r1 = scanner.Scan(fixedTime, null, null);
                Assert.Equal(ProjectActivityStatus.Running, r1.Projects[0].Status);

                // Overwrite with exact same byte length and exact same mtime
                File.WriteAllText(trPath, doneLine, System.Text.Encoding.UTF8);
                File.SetLastWriteTimeUtc(trPath, fixedTime);

                var r2 = scanner.Scan(fixedTime, null, null);
                Assert.Equal(ProjectActivityStatus.Completed, r2.Projects[0].Status);
                Assert.Equal(0, r2.RunningCount);
            }
        }

        [Fact]
        public void SqliteSteps_ToolResultStepAfterToolCall_NotMarkedTerminalPrematurely()
        {
            using (var tmp = new TempDir())
            {
                string convDir = Path.Combine(tmp.Path, ".gemini", "antigravity", "conversations");
                Directory.CreateDirectory(convDir);
                string dbPath = Path.Combine(convDir, "sess-tool-res.db");

                // Build StepWrapper.F5 { F4 { F2="run_command" } }
                var tcWriter = new ProtoWriter();
                tcWriter.WriteString(2, "run_command");
                var scWriter = new ProtoWriter();
                scWriter.WriteMessage(4, tcWriter.ToArray());
                var step1Writer = new ProtoWriter();
                step1Writer.WriteVarint(4, 3);
                step1Writer.WriteMessage(5, scWriter.ToArray());

                using (var conn = TestSqliteDb.Open(dbPath, createSchema: false, walMode: true))
                {
                    conn.Exec("CREATE TABLE steps (idx INTEGER PRIMARY KEY, status INTEGER, step_payload BLOB);");
                    conn.Exec("INSERT INTO steps (idx, status, step_payload) VALUES (1, 3, X'" + BitConverter.ToString(step1Writer.ToArray()).Replace("-", "") + "');");
                    // Step 2: DONE with no tool call right after ToolCall -> tool-result step, NOT terminal
                    conn.Exec("INSERT INTO steps (idx, status, step_payload) VALUES (2, 3, X'2003');");
                }

                var scanner = new ProjectActivityScanner(tmp.Path, "");
                var r = scanner.Scan(DateTime.UtcNow, null, null);
                Assert.Single(r.Projects);
                Assert.Equal(ProjectActivityStatus.Running, r.Projects[0].Status);
                Assert.Equal(1, r.RunningCount);
            }
        }

        [Fact]
        public void SqliteSteps_IntermediateTranscriptPreventsPrematureDbTerminalCompletion()
        {
            using (var tmp = new TempDir())
            {
                string convDir = Path.Combine(tmp.Path, ".gemini", "antigravity", "conversations");
                string logsDir = Path.Combine(tmp.Path, ".gemini", "antigravity", "brain", "sess-db-vs-tr", ".system_generated", "logs");
                Directory.CreateDirectory(convDir);
                Directory.CreateDirectory(logsDir);

                string dbPath = Path.Combine(convDir, "sess-db-vs-tr.db");
                using (var conn = TestSqliteDb.Open(dbPath, createSchema: false, walMode: true))
                {
                    conn.Exec("CREATE TABLE steps (idx INTEGER PRIMARY KEY, status INTEGER, step_payload BLOB);");
                    conn.Exec("INSERT INTO steps (idx, status, step_payload) VALUES (1, 3, X'2003');");
                }

                string trPath = Path.Combine(logsDir, "transcript.jsonl");
                File.WriteAllText(trPath, "{\"step_index\":1,\"source\":\"MODEL\",\"type\":\"GENERIC\",\"status\":\"DONE\",\"content\":\"tool ok\"}\n");

                var scanner = new ProjectActivityScanner(tmp.Path, "");
                var r = scanner.Scan(DateTime.UtcNow, null, null);
                Assert.Single(r.Projects);
                Assert.Equal(ProjectActivityStatus.Running, r.Projects[0].Status);
                Assert.Equal(1, r.RunningCount);
            }
        }

        [Fact]
        public void TokenScanner_WalMiddleFrameMutation_InvalidatesCache()
        {
            using (var tmp = new TempDir())
            {
                string convDir = Path.Combine(tmp.Path, ".gemini", "antigravity", "conversations");
                Directory.CreateDirectory(convDir);
                string dbPath = Path.Combine(convDir, "sess-wal-mid.db");
                string walPath = dbPath + "-wal";

                DateTime now = DateTime.UtcNow;
                using (var db = TestSqliteDb.Open(dbPath, walMode: true))
                {
                    db.Exec("PRAGMA wal_autocheckpoint=0;");
                    for (int i = 1; i <= 8; i++)
                    {
                        string bigLabel = "Gemini Neon " + new string('a', 1500);
                        byte[] blob = ProtoFixtures.GeneratorBlob(
                            modelLabel: bigLabel,
                            usageBlob: ProtoFixtures.ModelUsage(input: 100, totalOut: 50, visibleOut: 50, responseId: "wm-" + i),
                            timestampUtc: now);
                        db.InsertGen(i, blob);
                    }

                    Assert.True(File.Exists(walPath));
                    Assert.True(new FileInfo(walPath).Length > 8192);

                    DateTime fixedMtime = File.GetLastWriteTimeUtc(walPath);
                    var scanner = new TokenScanner(tmp.Path);

                    scanner.Scan(now.AddDays(-7), now, WeekMode.Rolling7Days, null);
                    Assert.Equal(1, scanner.LastReadCount);

                    // Unchanged -> cache hit
                    scanner.Scan(now.AddDays(-7), now, WeekMode.Rolling7Days, null);
                    Assert.Equal(0, scanner.LastReadCount);

                    // Mutate 1 byte strictly in the middle (leaving head 64 bytes, tail 64 bytes, length, and mtime identical)
                    using (var fs = new FileStream(walPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
                    {
                        long mid = fs.Length / 2;
                        fs.Seek(mid, SeekOrigin.Begin);
                        int b = fs.ReadByte();
                        fs.Seek(mid, SeekOrigin.Begin);
                        fs.WriteByte((byte)(b ^ 0xFF));
                        fs.Flush();
                    }
                    File.SetLastWriteTimeUtc(walPath, fixedMtime);

                    scanner.Scan(now.AddDays(-7), now, WeekMode.Rolling7Days, null);
                    Assert.Equal(1, scanner.LastReadCount);
                }
            }
        }
    }
}
