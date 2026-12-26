using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgUsage.Core;
using Xunit;

namespace AgUsage.Tests
{
    public class SqliteAndScannerTests
    {
        [Fact]
        public void Reader_DecodesProtoHandlesRetryMirrorDropAndKeepsDistinctRetry()
        {
            using (var tmp = new TempDir())
            {
                var dbPath = Path.Combine(tmp.Path, "s1.db");
                var ts = new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);
                using (var db = TestSqliteDb.Open(dbPath))
                {
                    var primary = ProtoFixtures.ModelUsage(modelId: 1298, input: 1000, totalOut: 300, reasoning: 100, visibleOut: 200, cacheRead: 500, responseId: "r-main");
                    var mirror = ProtoFixtures.ModelUsage(modelId: 1298, input: 1000, totalOut: 300, reasoning: 100, visibleOut: 200, cacheRead: 500);
                    var distinctRetry = ProtoFixtures.ModelUsage(modelId: 1298, input: 400, totalOut: 80, visibleOut: 80, responseId: "r-retry");
                    var blob = ProtoFixtures.GeneratorBlob(
                        modelId: 1298,
                        usageBlob: primary,
                        retryBlobs: new[] { mirror, mirror, distinctRetry },
                        timestampUtc: ts);
                    db.InsertGen(1, blob);
                }

                var events = ConversationDbReader.Read(new HistoryDb { Path = dbPath, Client = "App", SessionId = "s1" });
                // primary + 1 kept mirror (only ONE mirror dropped!) + distinctRetry = 3
                Assert.Equal(3, events.Count);
                Assert.Contains(events, e => e.DedupKey == "response:r-main" && e.InputTokens == 1000 && e.OutputTokens == 200 && e.ReasoningTokens == 100);
                Assert.Contains(events, e => e.DedupKey == "response:r-retry" && e.InputTokens == 400);
            }
        }

        [Fact]
        public void Reader_SplitsOutputAndReasoningCorrectly()
        {
            using (var tmp = new TempDir())
            {
                var dbPath = Path.Combine(tmp.Path, "split.db");
                var ts = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
                using (var db = TestSqliteDb.Open(dbPath))
                {
                    // Case 1: only f3 (totalOut=500) and f9 (reasoning=200), f10 omitted => output=300, reasoning=200
                    var u1 = ProtoFixtures.ModelUsage(input: 100, totalOut: 500, reasoning: 200, responseId: "r1");
                    // Case 2: f3=0, f10=250, f9=150 => totalOut=400, output=250, reasoning=150
                    var u2 = ProtoFixtures.ModelUsage(input: 100, totalOut: 0, visibleOut: 250, reasoning: 150, responseId: "r2");
                    // Case 3: non-token-bearing (all zero) => skipped
                    var u3 = ProtoFixtures.ModelUsage(responseId: "r-zero");
                    db.InsertGen(1, ProtoFixtures.GeneratorBlob(modelLabel: "gemini-neon", usageBlob: u1, timestampUtc: ts));
                    db.InsertGen(2, ProtoFixtures.GeneratorBlob(modelLabel: "gemini-neon", usageBlob: u2, timestampUtc: ts));
                    db.InsertGen(3, ProtoFixtures.GeneratorBlob(modelLabel: "gemini-neon", usageBlob: u3, timestampUtc: ts));
                }

                var events = ConversationDbReader.Read(new HistoryDb { Path = dbPath, Client = "App", SessionId = "split" });
                Assert.Equal(2, events.Count);
                var e1 = events.Single(e => e.DedupKey == "response:r1");
                Assert.Equal(300, e1.OutputTokens);
                Assert.Equal(200, e1.ReasoningTokens);
                var e2 = events.Single(e => e.DedupKey == "response:r2");
                Assert.Equal(250, e2.OutputTokens);
                Assert.Equal(150, e2.ReasoningTokens);
            }
        }

        [Fact]
        public void Reader_InheritsModelAcrossContinuationRowsAndUsesTimestampFallbacks()
        {
            using (var tmp = new TempDir())
            {
                var dbPath = Path.Combine(tmp.Path, "inherit.db");
                var genTs = new DateTime(2026, 12, 23, 8, 0, 0, DateTimeKind.Utc);
                var trajTs = new DateTime(2026, 12, 22, 6, 0, 0, DateTimeKind.Utc);
                using (var db = TestSqliteDb.Open(dbPath))
                {
                    db.EnsureTrajectoryTable();
                    db.InsertTrajectory(ProtoFixtures.TrajectoryBlob(trajTs));

                    // First row sets model + timestamp
                    db.InsertGen(1, ProtoFixtures.GeneratorBlob(
                        modelLabel: "model_placeholder_m402",
                        usageBlob: ProtoFixtures.ModelUsage(input: 500, visibleOut: 100, responseId: "r1"),
                        timestampUtc: genTs));

                    // Continuation row has NO model and NO timestamp -> inherits Claude Opus 5.5 and uses trajectory timestamp
                    db.InsertGen(2, ProtoFixtures.GeneratorBlob(
                        usageBlob: ProtoFixtures.ModelUsage(input: 300, visibleOut: 50, responseId: "r2")));
                }

                var events = ConversationDbReader.Read(new HistoryDb { Path = dbPath, Client = "CLI", SessionId = "inherit" });
                Assert.Equal(2, events.Count);
                var e1 = events.Single(e => e.DedupKey == "response:r1");
                var e2 = events.Single(e => e.DedupKey == "response:r2");
                Assert.Equal("claude-opus-5-5", e1.Model);
                Assert.Equal("claude-opus-5-5", e2.Model);
                Assert.Equal(genTs, e1.TimestampUtc);
                Assert.Equal(trajTs, e2.TimestampUtc);
            }
        }

        [Fact]
        public void Reader_MergesStepAndGenMetadataByIdentityUsingMaxPerField()
        {
            using (var tmp = new TempDir())
            {
                var dbPath = Path.Combine(tmp.Path, "merge.db");
                var stepTs = new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc);
                var genTs = new DateTime(2026, 12, 24, 9, 0, 5, DateTimeKind.Utc);
                using (var db = TestSqliteDb.Open(dbPath))
                {
                    db.EnsureStepsTable();
                    db.InsertStep(7, ProtoFixtures.StepBlob(
                        usageBlob: ProtoFixtures.ModelUsage(input: 1200, visibleOut: 100, cacheRead: 200, responseId: "shared-r"),
                        modelLabel: "Gemini 3.7 Flash (High)",
                        timestampUtc: stepTs));
                    db.InsertGen(1, ProtoFixtures.GeneratorBlob(
                        modelLabel: "model_placeholder_m298",
                        usageBlob: ProtoFixtures.ModelUsage(input: 1000, visibleOut: 250, reasoning: 90, cacheRead: 150, responseId: "shared-r"),
                        timestampUtc: genTs,
                        stepIndices: new ulong[] { 7 },
                        packSteps: true));
                }

                var events = ConversationDbReader.Read(new HistoryDb { Path = dbPath, Client = "App", SessionId = "merge" });
                Assert.Single(events);
                var ev = events[0];
                Assert.Equal("response:shared-r", ev.DedupKey);
                Assert.Equal("gemini-3.7-flash-high", ev.Model);
                Assert.Equal(1200, ev.InputTokens);
                Assert.Equal(250, ev.OutputTokens);
                Assert.Equal(90, ev.ReasoningTokens);
                Assert.Equal(200, ev.CacheReadTokens);
                Assert.Equal(stepTs, ev.TimestampUtc); // earlier timestamp at same rank wins
            }
        }

        [Fact]
        public void Reader_SkipsDbWithoutGenMetadata()
        {
            using (var tmp = new TempDir())
            {
                var dbPath = Path.Combine(tmp.Path, "conversation_summaries.db");
                using (var db = TestSqliteDb.Open(dbPath, createSchema: false))
                {
                    db.Exec("CREATE TABLE summaries (id TEXT PRIMARY KEY);");
                }

                var events = ConversationDbReader.Read(new HistoryDb { Path = dbPath, Client = "App", SessionId = "conversation_summaries" });
                Assert.Empty(events);
            }
        }

        [Fact]
        public void Reader_ReadsWalModeDbWhileWriterOpen()
        {
            using (var tmp = new TempDir())
            {
                var dbPath = Path.Combine(tmp.Path, "live-wal.db");
                var ts = DateTime.UtcNow.AddMinutes(-5);
                using (var writer = TestSqliteDb.Open(dbPath, createSchema: true, walMode: true))
                {
                    writer.InsertGen(1, ProtoFixtures.GeneratorBlob(
                        modelLabel: "gemini-neon",
                        usageBlob: ProtoFixtures.ModelUsage(input: 777, visibleOut: 111, responseId: "wal-1"),
                        timestampUtc: ts));

                    // Read while writer connection is still open and WAL file is active
                    var events = ConversationDbReader.Read(new HistoryDb { Path = dbPath, Client = "App", SessionId = "live-wal" });
                    Assert.Single(events);
                    Assert.Equal(777, events[0].InputTokens);
                    Assert.Equal(111, events[0].OutputTokens);
                }
            }
        }

        [Fact]
        public void Scanner_HandlesCorruptDbDedupesAcrossFilesAndCachesIncrementally()
        {
            using (var tmp = new TempDir())
            {
                string appConv = Path.Combine(tmp.Path, ".gemini", "antigravity", "conversations");
                string cliConv = Path.Combine(tmp.Path, ".gemini", "antigravity-cli", "conversations");
                string ideConv = Path.Combine(tmp.Path, ".gemini", "antigravity-ide", "conversations");
                string acpRoot = Path.Combine(tmp.Path, ".gemini", "antigravity-acp");
                Directory.CreateDirectory(appConv);
                Directory.CreateDirectory(cliConv);
                Directory.CreateDirectory(ideConv);
                Directory.CreateDirectory(acpRoot);

                var now = DateTime.UtcNow;
                // Valid DB in App
                string goodDb = Path.Combine(appConv, "session-a.db");
                using (var db = TestSqliteDb.Open(goodDb))
                {
                    // Recent (<1h)
                    db.InsertGen(1, ProtoFixtures.GeneratorBlob(
                        modelLabel: "model_placeholder_m298",
                        usageBlob: ProtoFixtures.ModelUsage(input: 1000, visibleOut: 200, responseId: "dup-1"),
                        timestampUtc: now.AddMinutes(-15)));
                    // Earlier in week
                    db.InsertGen(2, ProtoFixtures.GeneratorBlob(
                        modelLabel: "model_placeholder_m402",
                        usageBlob: ProtoFixtures.ModelUsage(input: 2000, visibleOut: 500, responseId: "old-week"),
                        timestampUtc: now.AddDays(-3)));
                    // Older than 35 days (pruned)
                    db.InsertGen(3, ProtoFixtures.GeneratorBlob(
                        modelLabel: "gemini-neon",
                        usageBlob: ProtoFixtures.ModelUsage(input: 9999, visibleOut: 9999, responseId: "ancient"),
                        timestampUtc: now.AddDays(-40)));
                }

                // Duplicate copy in CLI with same response id
                string dupDb = Path.Combine(cliConv, "session-a.db");
                File.Copy(goodDb, dupDb);

                // Corrupt DB in IDE
                string corruptDb = Path.Combine(ideConv, "bad.db");
                using (var db = TestSqliteDb.Open(corruptDb))
                {
                    db.InsertGen(1, new byte[] { 0xFF, 0xFF, 0xFF }); // invalid protobuf
                }

                // Check HistoryLocator client labels
                var found = HistoryLocator.FindDatabases(tmp.Path, null);
                Assert.Equal(3, found.Count);
                Assert.Contains(found, d => d.Client == "App");
                Assert.Contains(found, d => d.Client == "CLI");
                Assert.Contains(found, d => d.Client == "IDE");

                var scanner = new TokenScanner(tmp.Path);
                var start = WeekWindow.StartUtc(WeekMode.Rolling7Days, now, null);

                var r1 = scanner.Scan(start, now, WeekMode.Rolling7Days, null);
                Assert.Equal(3, r1.DatabasesFound);
                Assert.Equal(1, r1.DatabasesFailed);
                Assert.Equal(2, r1.Requests); // dup-1 deduplicated across App & CLI; ancient excluded
                Assert.Equal(1, r1.Sessions);
                Assert.Equal(3700, r1.TotalTokens); // 1200 + 2500
                Assert.Equal(1200, r1.LastHourTokens);
                Assert.True(r1.TodayTokens >= 1200);
                Assert.Equal(2, r1.Models.Count);
                Assert.Equal("claude-opus-5-5", r1.Models[0].Model); // sorted desc: 2500 > 1200
                Assert.Equal("gemini-3.7-flash-high", r1.Models[1].Model);
                Assert.Equal(2500, r1.FamilyTotals[ModelFamily.Claude]);
                Assert.Equal(1200, r1.FamilyTotals[ModelFamily.Gemini]);
                Assert.Equal(3, scanner.LastReadCount); // attempted 2 valid + 1 corrupt

                // Second scan with no changes: valid DBs served from cache!
                var r2 = scanner.Scan(start, now, WeekMode.Rolling7Days, null);
                Assert.Equal(3700, r2.TotalTokens);
                Assert.Equal(1, scanner.LastReadCount); // only previously-failed corrupt DB retried

                // Modify goodDb and ensure cache invalidates & re-reads it
                using (var db = TestSqliteDb.Open(goodDb))
                {
                    db.InsertGen(4, ProtoFixtures.GeneratorBlob(
                        modelLabel: "model_openai_gpt_oss_120b_medium",
                        usageBlob: ProtoFixtures.ModelUsage(input: 300, visibleOut: 100, responseId: "new-1"),
                        timestampUtc: now.AddMinutes(-2)));
                }
                var r3 = scanner.Scan(start, now, WeekMode.Rolling7Days, null);
                Assert.Equal(4100, r3.TotalTokens);
                Assert.Equal(3, r3.Requests);
                Assert.Equal(400, r3.FamilyTotals[ModelFamily.Gpt]);
                Assert.Equal(2, scanner.LastReadCount); // goodDb + corruptDb
            }
        }
    }
}
