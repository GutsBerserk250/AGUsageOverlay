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
                }
            }
        }
    }
}
