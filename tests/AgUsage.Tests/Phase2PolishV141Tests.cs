using System;
using System.IO;
using System.Linq;
using System.Text;
using AgUsage.Core;
using Xunit;

namespace AgUsage.Tests
{
    public sealed class Phase2PolishV141Tests
    {
        // ---- 1. Duplicate "· App" elimination ----

        [Theory]
        [InlineData("Antigravity App", "App", "Antigravity App")]
        [InlineData("antigravity app  ", " App ", "antigravity app")]
        [InlineData("MyApp", "App", "MyApp")]
        [InlineData("App", "App", "App")]
        [InlineData("AGUsageOverlay", "App", "AGUsageOverlay · App")]
        [InlineData("AGUsageOverlay", "CLI", "AGUsageOverlay · CLI")]
        [InlineData("Antigravity App", "CLI", "Antigravity App · CLI")]
        [InlineData("AGUsageOverlay", "", "AGUsageOverlay")]
        [InlineData("", "App", "App")]
        public void FormatProjectHeader_OmitsDuplicateAppSuffixOnly(string projectName, string client, string expected)
        {
            Assert.Equal(expected, ProjectActivity.FormatProjectHeader(projectName, client));
        }

        // ---- 2. Human-readable subagent labels (never raw hex hash) ----

        [Fact]
        public void ResolveHumanLabel_FollowsPriorityOrderAndNeverReturnsRawHexId()
        {
            const string sid = "ae3544ce-1122-3344-5566-778899aabbcc";

            // 1. Explicit title wins over role and action
            Assert.Equal("Auditoría SQLite", AgentActivity.ResolveHumanLabel(
                "Auditoría SQLite", "Especialista DB", "Leyendo archivos del proyecto…", sid, true, 1));

            // 2. Role wins when title is absent or raw hex / "Sesión <hex>"
            Assert.Equal("Especialista DB", AgentActivity.ResolveHumanLabel(
                "ae3544ce", "Especialista DB", "Leyendo archivos del proyecto…", sid, true, 1));
            Assert.Equal("Especialista DB", AgentActivity.ResolveHumanLabel(
                "Sesión ae3544ce", "Especialista DB", "Leyendo archivos del proyecto…", sid, true, 1));

            // 3. Last readable action wins when title and role are absent/raw
            Assert.Equal("Leyendo archivos del proyecto", AgentActivity.ResolveHumanLabel(
                "", "ae3544ce", "Leyendo archivos del proyecto…", sid, true, 1));

            // 4. Deterministic "Subagente #N" when everything is missing, raw hex, or generic fallback
            Assert.Equal("Subagente #1", AgentActivity.ResolveHumanLabel(
                "ae3544ce", sid, "Detenido · sin tareas en ejecución", sid, true, 1));
            Assert.Equal("Subagente #2", AgentActivity.ResolveHumanLabel(
                "550e8400-e29b-41d4-a716-446655440000", "", "Tarea finalizada · sistema detenido", sid, true, 2));

            // Non-subagent falls back to "Agente principal"
            Assert.Equal("Agente principal", AgentActivity.ResolveHumanLabel(
                "ae3544ce", "", "", sid, false, 1));

            // Existing AgentActivity with raw hex label is sanitized on display
            var rawAgent = new AgentActivity { SessionId = sid, IsSubagent = true, Label = "ae3544ce" };
            Assert.Equal("Subagente #3", AgentActivity.ResolveDisplayLabel(rawAgent, 3));
        }

        [Fact]
        public void Scanner_SubagentsWithoutTitleRoleOrAction_UseDeterministicSubagenteNumber_AndPreserveSessionId()
        {
            using (var tmp = new TempDir())
            {
                string parentId = "parent-aa00bb11-0001";
                string subA = "ae3544ce-0000-0000-0000-000000000001";
                string subB = "bf4655df-0000-0000-0000-000000000002";

                string pLogs = Path.Combine(tmp.Path, ".gemini", "antigravity", "brain", parentId, ".system_generated", "logs");
                string aLogs = Path.Combine(tmp.Path, ".gemini", "antigravity", "brain", subA, ".system_generated", "logs");
                string bLogs = Path.Combine(tmp.Path, ".gemini", "antigravity", "brain", subB, ".system_generated", "logs");
                Directory.CreateDirectory(pLogs);
                Directory.CreateDirectory(aLogs);
                Directory.CreateDirectory(bLogs);

                File.WriteAllText(Path.Combine(pLogs, "transcript.jsonl"),
                    "{\"step_index\":0,\"source\":\"USER_EXPLICIT\",\"type\":\"USER_INPUT\",\"status\":\"DONE\"," +
                    "\"workspaceUris\":[\"file:///c%3A/Dev/AGUsageOverlay\"],\"content\":\"Prueba subagentes\"}\n",
                    Encoding.UTF8);

                // Both subagents lack title, role, and tool/focus action -> deterministic Subagente #1 / #2
                File.WriteAllText(Path.Combine(aLogs, "transcript.jsonl"),
                    "{\"step_index\":0,\"source\":\"SYSTEM\",\"type\":\"SYSTEM_MESSAGE\",\"status\":\"DONE\"," +
                    "\"content\":\"sender=" + parentId + " hola\"}\n" +
                    "{\"step_index\":1,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",\"model\":\"gemini-helium-low\",\"content\":\"ok\"}\n",
                    Encoding.UTF8);
                File.WriteAllText(Path.Combine(bLogs, "transcript.jsonl"),
                    "{\"step_index\":0,\"source\":\"SYSTEM\",\"type\":\"SYSTEM_MESSAGE\",\"status\":\"DONE\"," +
                    "\"content\":\"sender=" + parentId + " hola\"}\n" +
                    "{\"step_index\":1,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",\"model\":\"gemini-neon-high\",\"content\":\"ok\"}\n",
                    Encoding.UTF8);

                var scanner = new ProjectActivityScanner(tmp.Path, "");
                var report = scanner.Scan(DateTime.UtcNow, null, null);
                var proj = report.Projects.Single(p => p.SessionId == parentId);

                var agA = proj.Agents.Single(a => a.SessionId == subA);
                var agB = proj.Agents.Single(a => a.SessionId == subB);

                Assert.Equal(subA, agA.SessionId);
                Assert.Equal(subB, agB.SessionId);
                Assert.Equal("Subagente #1", agA.Label);
                Assert.Equal("Subagente #2", agB.Label);
                Assert.False(AgentActivity.LooksLikeRawId(agA.Label, agA.SessionId));
                Assert.False(AgentActivity.LooksLikeRawId(agB.Label, agB.SessionId));
            }
        }

        // ---- 3. Unified model naming ----

        [Theory]
        [InlineData("gemini-helium-tiered-xhigh", "Gemini Helium (XHigh)")]
        [InlineData("gemini-neon-tiered-high", "Gemini Neon (High)")]
        [InlineData("gemini-3.5-flash-low", "Gemini 3.5 Flash (Low)")]
        [InlineData("model_placeholder_m298", "Gemini 3.7 Flash (High)")]
        [InlineData("model_placeholder_m402", "Claude Opus 5.5")]
        [InlineData("Gemini Helium (Low)", "Gemini Helium (Low)")]
        [InlineData("claude-opus-5-5", "Claude Opus 5.5")]
        [InlineData("gpt-oss-120b-medium", "GPT-OSS 120B (Medium)")]
        [InlineData("gemini-internal-model", "Gemini (interno)")]
        public void ModelNames_UnifiedDisplay_MatchesCardNormalization(string raw, string expected)
        {
            Assert.Equal(expected, ModelNames.UnifiedDisplay(raw));

            string baseModel, tier;
            ModelNames.SplitBaseAndTier(raw, out baseModel, out tier);
            string cardFormat = !string.IsNullOrEmpty(tier) ? baseModel + " (" + tier + ")" : baseModel;
            Assert.Equal(cardFormat, ModelNames.UnifiedDisplay(raw));
        }

        [Fact]
        public void TokenScanner_MergesEquivalentModelVariantsWithUnifiedDisplay()
        {
            using (var tmp = new TempDir())
            {
                string convDir = Path.Combine(tmp.Path, ".gemini", "antigravity", "conversations");
                Directory.CreateDirectory(convDir);
                string dbPath = Path.Combine(convDir, "unified.db");
                var now = DateTime.UtcNow;

                using (var db = TestSqliteDb.Open(dbPath))
                {
                    db.InsertGen(1, ProtoFixtures.GeneratorBlob(
                        modelLabel: "gemini-neon-tiered-high",
                        usageBlob: ProtoFixtures.ModelUsage(input: 1000, visibleOut: 200, responseId: "u1"),
                        timestampUtc: now.AddMinutes(-2)));
                    db.InsertGen(2, ProtoFixtures.GeneratorBlob(
                        modelLabel: "gemini-neon-high",
                        usageBlob: ProtoFixtures.ModelUsage(input: 500, visibleOut: 100, responseId: "u2"),
                        timestampUtc: now.AddMinutes(-1)));
                }

                var scanner = new TokenScanner(tmp.Path);
                var report = scanner.Scan(now.AddDays(-7), now, WeekMode.Rolling7Days, null);
                Assert.Single(report.Models);
                Assert.Equal("Gemini Neon (High)", report.Models[0].DisplayName);
                Assert.Equal(1800, report.Models[0].TotalTokens);
            }
        }

        // ---- 4. Header freshness indicator states ----

        [Fact]
        public void FormatFreshness_HandlesLiveAgeAndQuotaRefreshingStrictly()
        {
            var now = new DateTime(2026, 12, 31, 4, 0, 0, DateTimeKind.Utc);

            Assert.Equal("Sin actualizar", UsageState.FormatFreshness(new UsageState(), now));
            Assert.Equal("En vivo", UsageState.FormatFreshness(new UsageState { UpdatedUtc = now.AddSeconds(-4) }, now));
            Assert.Equal("En vivo", UsageState.FormatFreshness(new UsageState { UpdatedUtc = now.AddSeconds(-14) }, now));
            // TokensRefreshing alone must NOT display "Actualizando cuota"
            Assert.Equal("En vivo", UsageState.FormatFreshness(new UsageState { UpdatedUtc = now.AddSeconds(-5), TokensRefreshing = true }, now));
            Assert.Equal("Hace 15s", UsageState.FormatFreshness(new UsageState { UpdatedUtc = now.AddSeconds(-15) }, now));
            Assert.Equal("Hace 42s", UsageState.FormatFreshness(new UsageState { UpdatedUtc = now.AddSeconds(-42) }, now));
            Assert.Equal("Hace 1m", UsageState.FormatFreshness(new UsageState { UpdatedUtc = now.AddSeconds(-60) }, now));
            Assert.Equal("Hace 7m", UsageState.FormatFreshness(new UsageState { UpdatedUtc = now.AddMinutes(-7) }, now));
            Assert.Equal("Hace 2h", UsageState.FormatFreshness(new UsageState { UpdatedUtc = now.AddHours(-2) }, now));
            Assert.Equal("Actualizando cuota", UsageState.FormatFreshness(new UsageState { UpdatedUtc = now.AddSeconds(-3), QuotaRefreshing = true }, now));
            Assert.Equal("Actualizando cuota", UsageState.FormatFreshness(new UsageState { UpdatedUtc = now.AddMinutes(-5), QuotaRefreshing = true }, now));
        }

        // ---- 5. UiScale backward compatibility & clamping ----

        [Fact]
        public void SettingsStore_UiScale_IsBackwardCompatibleClampedAndRoundTrips()
        {
            using (var tmp = new TempDir())
            {
                string prevDir = SettingsStore.Dir;
                try
                {
                    SettingsStore.Dir = tmp.Path;

                    // Simulated v1.4.0 settings.json without UiScale
                    File.WriteAllText(Path.Combine(tmp.Path, "settings.json"),
                        "{\"QuotaRefreshSeconds\":30,\"RealtimePollSeconds\":2,\"ScalePercent\":100,\"OpacityPercent\":92,\"Compact\":false}",
                        new UTF8Encoding(false));
                    var legacy = SettingsStore.Load();
                    Assert.Equal(1.0f, legacy.UiScale);

                    // Below minimum -> clamped to 0.85
                    File.WriteAllText(Path.Combine(tmp.Path, "settings.json"), "{\"UiScale\":0.5}", new UTF8Encoding(false));
                    Assert.Equal(0.85f, SettingsStore.Load().UiScale);

                    // Above maximum -> clamped to 1.25
                    File.WriteAllText(Path.Combine(tmp.Path, "settings.json"), "{\"UiScale\":2.0}", new UTF8Encoding(false));
                    Assert.Equal(1.25f, SettingsStore.Load().UiScale);

                    // Zero / invalid -> safe default 1.0
                    File.WriteAllText(Path.Combine(tmp.Path, "settings.json"), "{\"UiScale\":0}", new UTF8Encoding(false));
                    Assert.Equal(1.0f, SettingsStore.Load().UiScale);
                    Assert.Equal(1.0f, AppSettings.ClampUiScale(float.NaN));
                    Assert.Equal(1.0f, AppSettings.ClampUiScale(float.PositiveInfinity));
                    Assert.Equal(1.0f, AppSettings.ClampUiScale(-1f));

                    // Valid custom value round-trips
                    var custom = new AppSettings { UiScale = 1.15f };
                    SettingsStore.Save(custom);
                    Assert.Equal(1.15f, SettingsStore.Load().UiScale, 4);
                }
                finally
                {
                    SettingsStore.Dir = prevDir;
                }
            }
        }
    }
}
