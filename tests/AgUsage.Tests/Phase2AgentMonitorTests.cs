using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AgUsage.Core;
using Xunit;

namespace AgUsage.Tests
{
    public sealed class Phase2AgentMonitorTests
    {
        // ---- ModelNames aliases & SplitBaseAndTier ----

        [Theory]
        [InlineData("gemini-helium-low", "Gemini Helium", "Low", "Gemini Helium (Low)")]
        [InlineData("gemini-helium-medium", "Gemini Helium", "Medium", "Gemini Helium (Medium)")]
        [InlineData("gemini-helium-high", "Gemini Helium", "High", "Gemini Helium (High)")]
        [InlineData("gemini-helium-xhigh", "Gemini Helium", "XHigh", "Gemini Helium (XHigh)")]
        [InlineData("gemini-helium-tiered-low", "Gemini Helium", "Low", "Gemini Helium (Low)")]
        [InlineData("gemini-helium-tiered-medium", "Gemini Helium", "Medium", "Gemini Helium (Medium)")]
        [InlineData("gemini-helium-tiered-high", "Gemini Helium", "High", "Gemini Helium (High)")]
        [InlineData("gemini-helium-tiered-xhigh", "Gemini Helium", "XHigh", "Gemini Helium (XHigh)")]
        [InlineData("gemini-4-hydrogen-tiered-high", "Gemini 4 Hydrogen", "High", "Gemini 4 Hydrogen (High)")]
        [InlineData("gemini-4-hydrogen-tiered-xhigh", "Gemini 4 Hydrogen", "XHigh", "Gemini 4 Hydrogen (XHigh)")]
        [InlineData("gemini-neon-tiered-medium", "Gemini Neon", "Medium", "Gemini Neon (Medium)")]
        [InlineData("gemini-carbon-tiered-high", "Gemini Carbon", "High", "Gemini Carbon (High)")]
        [InlineData("gemini-3.5-flash-extra-low", "Gemini 3.5 Flash", "Extra Low", "Gemini 3.5 Flash (Extra Low)")]
        [InlineData("gemini-3.5-flash-low", "Gemini 3.5 Flash", "Low", null)]
        [InlineData("model_placeholder_m298", "Gemini 3.7 Flash", "High", null)]
        [InlineData("model_placeholder_m402", "Claude Opus 5.5", "", null)]
        [InlineData("model_openai_gpt_oss_120b_medium", "GPT-OSS 120B", "Medium", null)]
        [InlineData("Gemini Helium (XHigh)", "Gemini Helium", "XHigh", null)]
        [InlineData("Gemini Helium (Low)", "Gemini Helium", "Low", null)]
        [InlineData("Gemini 3.7 Flash (High)", "Gemini 3.7 Flash", "High", null)]
        [InlineData("gemini-helium", "Gemini Helium", "", "Gemini Helium")]
        [InlineData("gemini-neon", "Gemini Neon", "", "Gemini Neon")]
        [InlineData("claude-opus-5-5", "Claude Opus 5.5", "", "Claude Opus 5.5")]
        [InlineData("Claude Opus 5.5", "Claude Opus 5.5", "", null)]
        [InlineData("gemini-3-flash-preview", "Gemini 3 Flash (Preview)", "", "Gemini 3 Flash (Preview)")]
        [InlineData("gemini-2.5-flash-thinking", "Gemini 2.5 Flash (Thinking)", "", "Gemini 2.5 Flash (Thinking)")]
        [InlineData("gemini-internal-model", "Gemini (interno)", "", "Gemini (interno)")]
        [InlineData("Modelo desconocido", "Modelo desconocido", "", null)]
        [InlineData("Modelo m999", "Modelo m999", "", null)]
        [InlineData("", "", "", null)]
        [InlineData(null, "", "", null)]
        public void ModelNames_SplitBaseAndTier_AndAliases_AreExactAndNeverInventTier(
            string input,
            string expectedBase,
            string expectedTier,
            string expectedDisplay)
        {
            string baseModel, tier;
            ModelNames.SplitBaseAndTier(input, out baseModel, out tier);
            Assert.Equal(expectedBase, baseModel);
            Assert.Equal(expectedTier, tier);

            if (expectedDisplay != null)
            {
                Assert.Equal(expectedDisplay, ModelNames.Display(input));
            }
        }

        // ---- invoke_subagent correlation ----

        [Fact]
        public void ParseSubagentLinksFromText_PairsBatchedCallsWithCreatedConversationIds()
        {
            string text =
                "{\"step_index\":10,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",\"model\":\"gemini-helium-low\"," +
                "\"tool_calls\":[" +
                "{\"name\":\"read_file\",\"args\":{\"Path\":\"a.cs\"}}," +
                "{\"name\":\"invoke_subagent\",\"args\":{\"Model\":\"\\\"pro\\\"\",\"Role\":\"\\\"Arquitecto Núcleo\\\"\",\"TypeName\":\"\\\"self\\\"\"}}," +
                "{\"name\":\"invoke_subagent\",\"args\":{\"Model\":\"\\\"flash\\\"\",\"Role\":\"\\\"Verificador QA\\\"\",\"TypeName\":\"\\\"self\\\"\"}}" +
                "]}\n" +
                "{\"step_index\":11,\"source\":\"MODEL\",\"type\":\"GENERIC\",\"status\":\"DONE\",\"content\":\"file contents\"}\n" +
                "{\"step_index\":12,\"source\":\"MODEL\",\"type\":\"GENERIC\",\"status\":\"DONE\",\"content\":\"Created the following subagent:\\n{\\n  \\\"conversationId\\\":  \\\"child-uuid-0001\\\",\\n  \\\"logAbsoluteUri\\\":  \\\"file:///tmp/1\\\"\\n}\"}\n" +
                "{\"step_index\":13,\"source\":\"MODEL\",\"type\":\"GENERIC\",\"status\":\"DONE\",\"content\":\"Created the following subagent:\\n{\\n  \\\"conversationId\\\":  \\\"child-uuid-0002\\\",\\n  \\\"logAbsoluteUri\\\":  \\\"file:///tmp/2\\\"\\n}\"}\n";

            var links = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            ProjectActivityScanner.ParseSubagentLinksFromText(text, links);

            Assert.Equal(2, links.Count);
            Assert.Equal("Arquitecto Núcleo", links["child-uuid-0001"]);
            Assert.Equal("Verificador QA", links["child-uuid-0002"]);
        }

        // ---- Parent-child inheritance & absence of tier ----

        [Fact]
        public void Scanner_CorrelatesParentChild_InheritsWorkspaceEvenWhenParentOlderThan10Min_AndNeverInventsTier()
        {
            using (var tmp = new TempDir())
            {
                string parentId = "parent-aa11bb22-0001";
                string child1Id = "child-cc33dd44-0001";
                string child2Id = "child-ee55ff66-0002";

                string parentLogs = BrainLogsDir(tmp.Path, parentId);
                string child1Logs = BrainLogsDir(tmp.Path, child1Id);
                string child2Logs = BrainLogsDir(tmp.Path, child2Id);
                Directory.CreateDirectory(parentLogs);
                Directory.CreateDirectory(child1Logs);
                Directory.CreateDirectory(child2Logs);

                string parentTr = Path.Combine(parentLogs, "transcript.jsonl");
                File.WriteAllText(parentTr,
                    "{\"step_index\":0,\"source\":\"USER_EXPLICIT\",\"type\":\"USER_INPUT\",\"status\":\"DONE\"," +
                    "\"workspaceUris\":[\"file:///c%3A/Dev/ProyectoRaiz\"]," +
                    "\"content\":\"<USER_SETTINGS_CHANGE>The user changed setting `Model Selection` from None to Claude Opus 5.5. No need to comment on this change.</USER_SETTINGS_CHANGE>\"}\n" +
                    "{\"step_index\":1,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",\"model\":\"claude-opus-5-5\"," +
                    "\"tool_calls\":[" +
                    "{\"name\":\"invoke_subagent\",\"args\":{\"Role\":\"\\\"Especialista DB\\\"\"}}," +
                    "{\"name\":\"invoke_subagent\",\"args\":{\"Role\":\"\\\"Auditor UI\\\"\"}}" +
                    "]}\n" +
                    "{\"step_index\":2,\"source\":\"MODEL\",\"type\":\"GENERIC\",\"status\":\"DONE\",\"content\":\"Created the following subagent:\\n{\\n  \\\"conversationId\\\": \\\"" + child1Id + "\\\"\\n}\"}\n" +
                    "{\"step_index\":3,\"source\":\"MODEL\",\"type\":\"GENERIC\",\"status\":\"DONE\",\"content\":\"Created the following subagent:\\n{\\n  \\\"conversationId\\\": \\\"" + child2Id + "\\\"\\n}\"}\n",
                    Encoding.UTF8);

                // Make parent transcript 20 minutes old (idle waiting for children).
                File.SetLastWriteTimeUtc(parentTr, DateTime.UtcNow.AddMinutes(-20));

                // Child 1: sender=<parentId>, NO workspaceUris, model without tier ("gemini-neon")
                string child1Tr = Path.Combine(child1Logs, "transcript.jsonl");
                File.WriteAllText(child1Tr,
                    "{\"step_index\":0,\"source\":\"SYSTEM\",\"type\":\"SYSTEM_MESSAGE\",\"status\":\"DONE\"," +
                    "\"content\":\"sender=" + parentId + " revisa SQLite\"}\n" +
                    "{\"step_index\":1,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",\"model\":\"gemini-neon\"," +
                    "\"tool_calls\":[{\"name\":\"update_focus\",\"args\":{\"focus\":\"\\\"Revisando WAL\\\"\"}}]}\n",
                    Encoding.UTF8);

                // Child 2: NO sender= and NO workspaceUris, correlated ONLY via parent's invoke_subagent!
                string child2Tr = Path.Combine(child2Logs, "transcript.jsonl");
                File.WriteAllText(child2Tr,
                    "{\"step_index\":0,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",\"model\":\"gemini-helium-low\"," +
                    "\"tool_calls\":[{\"name\":\"ask_question\",\"args\":{\"question\":\"¿Confirmas?\"}}]}\n",
                    Encoding.UTF8);

                var scanner = new ProjectActivityScanner(tmp.Path, "");
                var report = scanner.Scan(DateTime.UtcNow, null, null);

                // Child 1 linked via sender=, Child 2 linked via parent invoke_subagent -> single root project!
                var rootProj = report.Projects.SingleOrDefault(p => p.SessionId == parentId);
                Assert.NotNull(rootProj);
                Assert.Equal("ProyectoRaiz", rootProj.ProjectName);
                Assert.Equal(ProjectActivityStatus.Running, rootProj.Status);
                Assert.Equal(1, report.RunningCount);
                Assert.Equal("Claude Opus 5.5", rootProj.ModelDisplay);
                Assert.Equal("", rootProj.TierDisplay);

                // Wait: child 2 has NO sender=, so it can only correlate if it's in rawNodes and parent is pulled in by child 1.
                Assert.Equal(3, rootProj.Agents.Count);

                var parentAg = rootProj.Agents.Single(a => a.SessionId == parentId);
                Assert.False(parentAg.IsSubagent);
                Assert.Equal("Claude Opus 5.5", parentAg.ModelDisplay);
                Assert.Equal("", parentAg.TierDisplay);
                Assert.Equal(ProjectActivityStatus.Idle, parentAg.Status);

                var c1Ag = rootProj.Agents.Single(a => a.SessionId == child1Id);
                Assert.True(c1Ag.IsSubagent);
                Assert.Equal(parentId, c1Ag.ParentSessionId);
                Assert.Equal("Especialista DB", c1Ag.Label);
                Assert.Equal("Gemini Neon", c1Ag.ModelDisplay);
                Assert.Equal("", c1Ag.TierDisplay); // No suffix -> MUST stay empty
                Assert.Equal(ProjectActivityStatus.Running, c1Ag.Status);

                var c2Ag = rootProj.Agents.Single(a => a.SessionId == child2Id);
                Assert.True(c2Ag.IsSubagent);
                Assert.Equal(parentId, c2Ag.ParentSessionId);
                Assert.Equal("Auditor UI", c2Ag.Label);
                Assert.Equal("Gemini Helium", c2Ag.ModelDisplay);
                Assert.Equal("Low", c2Ag.TierDisplay);
                Assert.Equal(ProjectActivityStatus.Waiting, c2Ag.Status);

                // Sorted most active first: Running -> Waiting -> Idle
                Assert.Equal(child1Id, rootProj.Agents[0].SessionId);
                Assert.Equal(child2Id, rootProj.Agents[1].SessionId);
                Assert.Equal(parentId, rootProj.Agents[2].SessionId);
            }
        }

        [Fact]
        public void Scanner_UserSettingsChange_FillsMatchingTierOrNewerModel_WithoutCrossModelLeak()
        {
            using (var tmp = new TempDir())
            {
                // Case 1: Matching base model adopts real tier from <USER_SETTINGS_CHANGE>.
                string sMatch = "sess-usc-match";
                string logs1 = BrainLogsDir(tmp.Path, sMatch);
                Directory.CreateDirectory(logs1);
                File.WriteAllText(Path.Combine(logs1, "transcript.jsonl"),
                    "{\"step_index\":0,\"source\":\"USER_EXPLICIT\",\"type\":\"USER_INPUT\",\"status\":\"DONE\"," +
                    "\"content\":\"<USER_SETTINGS_CHANGE>The user changed setting `Model Selection` from None to Gemini Helium (Low). No need to comment.</USER_SETTINGS_CHANGE>\"}\n" +
                    "{\"step_index\":1,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",\"model\":\"gemini-helium\"," +
                    "\"tool_calls\":[{\"name\":\"update_focus\",\"args\":{\"focus\":\"\\\"ok\\\"\"}}]}\n",
                    Encoding.UTF8);

                // Case 2: Older <USER_SETTINGS_CHANGE> for DIFFERENT model must NOT leak its tier onto gemini-helium.
                string sDiff = "sess-usc-diff";
                string logs2 = BrainLogsDir(tmp.Path, sDiff);
                Directory.CreateDirectory(logs2);
                File.WriteAllText(Path.Combine(logs2, "transcript.jsonl"),
                    "{\"step_index\":0,\"source\":\"USER_EXPLICIT\",\"type\":\"USER_INPUT\",\"status\":\"DONE\"," +
                    "\"content\":\"<USER_SETTINGS_CHANGE>The user changed setting `Model Selection` from None to Gemini Neon (High). No need to comment.</USER_SETTINGS_CHANGE>\"}\n" +
                    "{\"step_index\":1,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",\"model\":\"gemini-helium\"," +
                    "\"tool_calls\":[{\"name\":\"update_focus\",\"args\":{\"focus\":\"\\\"ok\\\"\"}}]}\n",
                    Encoding.UTF8);

                // Case 3: Newer <USER_SETTINGS_CHANGE> after last PLANNER_RESPONSE updates model and tier.
                string sNewer = "sess-usc-newer";
                string logs3 = BrainLogsDir(tmp.Path, sNewer);
                Directory.CreateDirectory(logs3);
                File.WriteAllText(Path.Combine(logs3, "transcript.jsonl"),
                    "{\"step_index\":0,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",\"model\":\"gemini-helium-low\"," +
                    "\"content\":\"Listo\"}\n" +
                    "{\"step_index\":1,\"source\":\"USER_EXPLICIT\",\"type\":\"USER_INPUT\",\"status\":\"DONE\"," +
                    "\"content\":\"<USER_SETTINGS_CHANGE>The user changed setting `Model Selection` from Gemini Helium (Low) to Gemini Neon (High). No need to comment.</USER_SETTINGS_CHANGE>\"}\n",
                    Encoding.UTF8);

                var scanner = new ProjectActivityScanner(tmp.Path, "");
                var report = scanner.Scan(DateTime.UtcNow, null, null);

                var p1 = report.Projects.Single(p => p.SessionId == sMatch);
                Assert.Equal("Gemini Helium", p1.Agents[0].ModelDisplay);
                Assert.Equal("Low", p1.Agents[0].TierDisplay);

                var p2 = report.Projects.Single(p => p.SessionId == sDiff);
                Assert.Equal("Gemini Helium", p2.Agents[0].ModelDisplay);
                Assert.Equal("", p2.Agents[0].TierDisplay);

                var p3 = report.Projects.Single(p => p.SessionId == sNewer);
                Assert.Equal("Gemini Neon", p3.Agents[0].ModelDisplay);
                Assert.Equal("High", p3.Agents[0].TierDisplay);
            }
        }

        [Fact]
        public void Scanner_CircularParentLinks_DoNotHangOrThrow()
        {
            using (var tmp = new TempDir())
            {
                string aId = "cycle-agent-0001";
                string bId = "cycle-agent-0002";
                Directory.CreateDirectory(BrainLogsDir(tmp.Path, aId));
                Directory.CreateDirectory(BrainLogsDir(tmp.Path, bId));

                File.WriteAllText(Path.Combine(BrainLogsDir(tmp.Path, aId), "transcript.jsonl"),
                    "{\"step_index\":0,\"source\":\"SYSTEM\",\"type\":\"SYSTEM_MESSAGE\",\"status\":\"DONE\",\"content\":\"sender=" + bId + "\"}\n" +
                    "{\"step_index\":1,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",\"model\":\"gemini-helium-low\",\"tool_calls\":[{\"name\":\"read_file\",\"args\":{}}]}\n");
                File.WriteAllText(Path.Combine(BrainLogsDir(tmp.Path, bId), "transcript.jsonl"),
                    "{\"step_index\":0,\"source\":\"SYSTEM\",\"type\":\"SYSTEM_MESSAGE\",\"status\":\"DONE\",\"content\":\"sender=" + aId + "\"}\n" +
                    "{\"step_index\":1,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",\"model\":\"gemini-neon-high\",\"tool_calls\":[{\"name\":\"read_file\",\"args\":{}}]}\n");

                var scanner = new ProjectActivityScanner(tmp.Path, "");
                var report = scanner.Scan(DateTime.UtcNow, null, null);
                Assert.NotEmpty(report.Projects);
            }
        }

        // ---- BuildActivityFingerprint ----

        [Fact]
        public void BuildActivityFingerprint_ChangesOnAgentCountStatusModelOrTierChange()
        {
            DateTime t = new DateTime(2026, 12, 30, 1, 0, 0, DateTimeKind.Utc);
            ActivityReport Make(int count, ProjectActivityStatus st, string model, string tier, string projTier = "Low")
            {
                var agents = new List<AgentActivity>
                {
                    new AgentActivity
                    {
                        SessionId = "ag-1",
                        ParentSessionId = "",
                        IsSubagent = false,
                        Label = "ag-1",
                        Status = st,
                        ModelDisplay = model,
                        TierDisplay = tier,
                        LastActivityUtc = t,
                    }
                };
                if (count > 1)
                {
                    agents.Add(new AgentActivity
                    {
                        SessionId = "ag-2",
                        ParentSessionId = "ag-1",
                        IsSubagent = true,
                        Label = "Worker",
                        Status = ProjectActivityStatus.Running,
                        ModelDisplay = "Gemini Helium",
                        TierDisplay = "Low",
                        LastActivityUtc = t,
                    });
                }
                return new ActivityReport
                {
                    RunningCount = 1,
                    Projects = new List<ProjectActivity>
                    {
                        new ProjectActivity
                        {
                            SessionId = "ag-1",
                            ProjectName = "Demo",
                            ModelDisplay = model,
                            TierDisplay = projTier,
                            Status = ProjectActivityStatus.Running,
                            LastActivityUtc = t,
                            Agents = agents,
                        }
                    }
                };
            }

            string fpBase = UsageEngine.BuildActivityFingerprint(Make(1, ProjectActivityStatus.Running, "Gemini Helium", "Low"));
            string fpSame = UsageEngine.BuildActivityFingerprint(Make(1, ProjectActivityStatus.Running, "Gemini Helium", "Low"));
            string fpCount = UsageEngine.BuildActivityFingerprint(Make(2, ProjectActivityStatus.Running, "Gemini Helium", "Low"));
            string fpStatus = UsageEngine.BuildActivityFingerprint(Make(1, ProjectActivityStatus.Waiting, "Gemini Helium", "Low"));
            string fpModel = UsageEngine.BuildActivityFingerprint(Make(1, ProjectActivityStatus.Running, "Gemini Neon", "Low"));
            string fpTier = UsageEngine.BuildActivityFingerprint(Make(1, ProjectActivityStatus.Running, "Gemini Helium", "XHigh"));
            string fpNoTier = UsageEngine.BuildActivityFingerprint(Make(1, ProjectActivityStatus.Running, "Gemini Helium", ""));
            string fpProjTier = UsageEngine.BuildActivityFingerprint(Make(1, ProjectActivityStatus.Running, "Gemini Helium", "Low", projTier: "High"));

            Assert.Equal(fpBase, fpSame);
            Assert.NotEqual(fpBase, fpCount);
            Assert.NotEqual(fpBase, fpStatus);
            Assert.NotEqual(fpBase, fpModel);
            Assert.NotEqual(fpBase, fpTier);
            Assert.NotEqual(fpBase, fpNoTier);
            Assert.NotEqual(fpBase, fpProjTier);
        }

        // ---- Controlled real-time simulator: parent + 3 subagents + live model/tier changes ----

        [Fact]
        public async Task UsageEngine_Simulator_ParentPlusThreeSubagents_AndLiveModelTierTransitions()
        {
            using (var tmp = new TempDir())
            {
                string parentId = "sim-parent-0001";
                string sub1Id = "sim-sub-arch-0002";
                string sub2Id = "sim-sub-impl-0003";
                string sub3Id = "sim-sub-verf-0004";

                string pLogs = BrainLogsDir(tmp.Path, parentId);
                string s1Logs = BrainLogsDir(tmp.Path, sub1Id);
                string s2Logs = BrainLogsDir(tmp.Path, sub2Id);
                string s3Logs = BrainLogsDir(tmp.Path, sub3Id);
                Directory.CreateDirectory(pLogs);
                Directory.CreateDirectory(s1Logs);
                Directory.CreateDirectory(s2Logs);
                Directory.CreateDirectory(s3Logs);

                // Parent with workspaceUris + 3 invoked subagents + gemini-helium-low
                File.WriteAllText(Path.Combine(pLogs, "transcript.jsonl"),
                    "{\"step_index\":0,\"source\":\"USER_EXPLICIT\",\"type\":\"USER_INPUT\",\"status\":\"DONE\"," +
                    "\"workspaceUris\":[\"file:///c%3A/Dev/AGUsageOverlay\"],\"content\":\"Ejecuta Fase 2\"}\n" +
                    "{\"step_index\":1,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",\"model\":\"gemini-helium-low\"," +
                    "\"tool_calls\":[" +
                    "{\"name\":\"invoke_subagent\",\"args\":{\"Role\":\"\\\"Architect\\\"\"}}," +
                    "{\"name\":\"invoke_subagent\",\"args\":{\"Role\":\"\\\"Implementer\\\"\"}}," +
                    "{\"name\":\"invoke_subagent\",\"args\":{\"Role\":\"\\\"Verifier\\\"\"}}" +
                    "]}\n" +
                    "{\"step_index\":2,\"source\":\"MODEL\",\"type\":\"GENERIC\",\"status\":\"DONE\",\"content\":\"Created the following subagent:\\n{\\n  \\\"conversationId\\\": \\\"" + sub1Id + "\\\"\\n}\"}\n" +
                    "{\"step_index\":3,\"source\":\"MODEL\",\"type\":\"GENERIC\",\"status\":\"DONE\",\"content\":\"Created the following subagent:\\n{\\n  \\\"conversationId\\\": \\\"" + sub2Id + "\\\"\\n}\"}\n" +
                    "{\"step_index\":4,\"source\":\"MODEL\",\"type\":\"GENERIC\",\"status\":\"DONE\",\"content\":\"Created the following subagent:\\n{\\n  \\\"conversationId\\\": \\\"" + sub3Id + "\\\"\\n}\"}\n",
                    Encoding.UTF8);

                // Subagent 1: Running, Gemini Neon (High), no workspaceUris (inherits from parent)
                string s1Path = Path.Combine(s1Logs, "transcript.jsonl");
                File.WriteAllText(s1Path,
                    "{\"step_index\":0,\"source\":\"SYSTEM\",\"type\":\"SYSTEM_MESSAGE\",\"status\":\"DONE\",\"content\":\"sender=" + parentId + " design\"}\n" +
                    "{\"step_index\":1,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",\"model\":\"gemini-neon-high\"," +
                    "\"tool_calls\":[{\"name\":\"update_focus\",\"args\":{\"focus\":\"\\\"Designing architecture\\\"\"}}]}\n",
                    Encoding.UTF8);

                // Subagent 2: Running, Gemini Helium (XHigh)
                string s2Path = Path.Combine(s2Logs, "transcript.jsonl");
                File.WriteAllText(s2Path,
                    "{\"step_index\":0,\"source\":\"SYSTEM\",\"type\":\"SYSTEM_MESSAGE\",\"status\":\"DONE\",\"content\":\"sender=" + parentId + " implement\"}\n" +
                    "{\"step_index\":1,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",\"model\":\"gemini-helium-tiered-xhigh\"," +
                    "\"tool_calls\":[{\"name\":\"update_focus\",\"args\":{\"focus\":\"\\\"Coding scanner\\\"\"}}]}\n",
                    Encoding.UTF8);

                // Subagent 3: Waiting, Claude Opus 5.5 (NO tier!)
                string s3Path = Path.Combine(s3Logs, "transcript.jsonl");
                File.WriteAllText(s3Path,
                    "{\"step_index\":0,\"source\":\"SYSTEM\",\"type\":\"SYSTEM_MESSAGE\",\"status\":\"DONE\",\"content\":\"sender=" + parentId + " verify\"}\n" +
                    "{\"step_index\":1,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",\"model\":\"claude-opus-5-5\"," +
                    "\"tool_calls\":[{\"name\":\"ask_question\",\"args\":{\"question\":\"¿Listo para QA?\"}}]}\n",
                    Encoding.UTF8);

                var gotInitial = new TaskCompletionSource<UsageState>(TaskCreationOptions.RunContinuationsAsynchronously);
                var gotEscalated = new TaskCompletionSource<UsageState>(TaskCreationOptions.RunContinuationsAsynchronously);

                var settings = new AppSettings
                {
                    RealtimePollSeconds = 1,
                    QuotaRefreshSeconds = 300,
                };

                using (var engine = new UsageEngine(settings, tmp.Path, ct =>
                    Task.FromResult(new QuotaSnapshot { Status = QuotaStatus.Ok, FetchedUtc = DateTime.UtcNow })))
                {
                    engine.StateChanged += st =>
                    {
                        var proj = st.Activity != null
                            ? st.Activity.Projects.FirstOrDefault(p => p.SessionId == parentId)
                            : null;
                        if (proj == null || proj.Agents == null || proj.Agents.Count != 4)
                            return;

                        if (!gotInitial.Task.IsCompleted)
                        {
                            gotInitial.TrySetResult(st);
                        }

                        var arch = proj.Agents.FirstOrDefault(a => a.SessionId == sub1Id);
                        var verf = proj.Agents.FirstOrDefault(a => a.SessionId == sub3Id);
                        if (arch != null && arch.ModelDisplay == "Gemini Carbon" && arch.TierDisplay == "XHigh" &&
                            verf != null && verf.ModelDisplay == "Gemini Helium" && verf.TierDisplay == "Low" &&
                            verf.Status == ProjectActivityStatus.Completed)
                        {
                            gotEscalated.TrySetResult(st);
                        }
                    };

                    engine.Start();
                    await Task.WhenAny(gotInitial.Task, Task.Delay(5000));
                    Assert.True(gotInitial.Task.IsCompletedSuccessfully);

                    var initState = await gotInitial.Task;
                    var initProj = initState.Activity.Projects.Single(p => p.SessionId == parentId);
                    Assert.Equal("AGUsageOverlay", initProj.ProjectName);
                    Assert.Equal(ProjectActivityStatus.Running, initProj.Status);
                    Assert.Equal(4, initProj.Agents.Count);

                    var pAg = initProj.Agents.Single(a => a.SessionId == parentId);
                    Assert.False(pAg.IsSubagent);
                    Assert.Equal("Gemini Helium", pAg.ModelDisplay);
                    Assert.Equal("Low", pAg.TierDisplay);

                    var a1 = initProj.Agents.Single(a => a.SessionId == sub1Id);
                    Assert.True(a1.IsSubagent);
                    Assert.Equal("Architect", a1.Label);
                    Assert.Equal("Gemini Neon", a1.ModelDisplay);
                    Assert.Equal("High", a1.TierDisplay);
                    Assert.Equal(ProjectActivityStatus.Running, a1.Status);

                    var a2 = initProj.Agents.Single(a => a.SessionId == sub2Id);
                    Assert.True(a2.IsSubagent);
                    Assert.Equal("Implementer", a2.Label);
                    Assert.Equal("Gemini Helium", a2.ModelDisplay);
                    Assert.Equal("XHigh", a2.TierDisplay);
                    Assert.Equal(ProjectActivityStatus.Running, a2.Status);

                    var a3 = initProj.Agents.Single(a => a.SessionId == sub3Id);
                    Assert.True(a3.IsSubagent);
                    Assert.Equal("Verifier", a3.Label);
                    Assert.Equal("Claude Opus 5.5", a3.ModelDisplay);
                    Assert.Equal("", a3.TierDisplay);
                    Assert.Equal(ProjectActivityStatus.Waiting, a3.Status);

                    // Live transition: escalate Architect to gemini-carbon-tiered-xhigh and finish Verifier on gemini-helium-low
                    File.AppendAllText(s1Path,
                        "{\"step_index\":2,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",\"model\":\"gemini-carbon-tiered-xhigh\"," +
                        "\"tool_calls\":[{\"name\":\"update_focus\",\"args\":{\"focus\":\"\\\"Deep root-cause analysis\\\"\"}}]}\n",
                        Encoding.UTF8);
                    File.AppendAllText(s3Path,
                        "{\"step_index\":2,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",\"model\":\"gemini-helium-low\"," +
                        "\"content\":\"QA completado sin errores.\"}\n",
                        Encoding.UTF8);

                    await Task.WhenAny(gotEscalated.Task, Task.Delay(5000));
                    Assert.True(gotEscalated.Task.IsCompletedSuccessfully);

                    var updState = await gotEscalated.Task;
                    var updProj = updState.Activity.Projects.Single(p => p.SessionId == parentId);
                    var updArch = updProj.Agents.Single(a => a.SessionId == sub1Id);
                    Assert.Equal("Gemini Carbon", updArch.ModelDisplay);
                    Assert.Equal("XHigh", updArch.TierDisplay);
                    Assert.Equal(ProjectActivityStatus.Running, updArch.Status);

                    var updVerf = updProj.Agents.Single(a => a.SessionId == sub3Id);
                    Assert.Equal("Gemini Helium", updVerf.ModelDisplay);
                    Assert.Equal("Low", updVerf.TierDisplay);
                    Assert.Equal(ProjectActivityStatus.Completed, updVerf.Status);
                }
            }
        }

        private static string BrainLogsDir(string homeDir, string sessionId)
        {
            return Path.Combine(homeDir, ".gemini", "antigravity", "brain", sessionId, ".system_generated", "logs");
        }
    }
}
