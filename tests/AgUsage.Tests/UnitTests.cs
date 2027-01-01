using System;
using System.Collections.Generic;
using System.IO;
using AgUsage.Core;
using Xunit;

namespace AgUsage.Tests
{
    [Collection("SettingsStore")]
    public class UnitTests
    {
        // ---- Json ----

        [Fact]
        public void Json_RoundTripsComplexTypesAndUnicodeEscapes()
        {
            var input = new Dictionary<string, object>
            {
                { "str", "hola \"mundo\"\n\t\\/\b\f\r" },
                { "unicode", "café \u00E9 😀" },
                { "num", 1234.5678 },
                { "neg", -42.5 },
                { "flag", true },
                { "off", false },
                { "empty", null },
                { "arr", new List<object> { 1.0, "dos", null, new Dictionary<string, object> { { "k", "v" } } } },
            };

            string serialized = Json.Serialize(input);
            var parsed = Json.Parse(serialized) as Dictionary<string, object>;
            Assert.NotNull(parsed);
            Assert.Equal("hola \"mundo\"\n\t\\/\b\f\r", parsed["str"]);
            Assert.Equal("café é 😀", parsed["unicode"]);
            Assert.Equal(1234.5678, (double)parsed["num"], 6);
            Assert.Equal(-42.5, (double)parsed["neg"], 6);
            Assert.Equal(true, parsed["flag"]);
            Assert.Equal(false, parsed["off"]);
            Assert.Null(parsed["empty"]);

            var arr = parsed["arr"] as List<object>;
            Assert.NotNull(arr);
            Assert.Equal(4, arr.Count);
            Assert.Equal("dos", arr[1]);
        }

        [Fact]
        public void Json_ParsesSurrogatePairEscape()
        {
            var parsed = Json.Parse("\"\\uD83D\\uDE00 \\u0041\"");
            Assert.Equal("😀 A", parsed);
        }

        [Theory]
        [InlineData("")]
        [InlineData("{bad}")]
        [InlineData("[1,2")]
        [InlineData("\"unterminated")]
        [InlineData("123 trailing")]
        public void Json_ThrowsFormatExceptionOnInvalidInput(string raw)
        {
            Assert.Throws<FormatException>(() => Json.Parse(raw));
        }

        // ---- Fmt ----

        [Theory]
        [InlineData(0L, "0")]
        [InlineData(987L, "987")]
        [InlineData(12340L, "12.3 K")]
        [InlineData(250000L, "250 K")]
        [InlineData(4560000L, "4.56 M")]
        [InlineData(1200000000L, "1.2 B")]
        public void Fmt_TokensFormatsCorrectly(long n, string expected)
        {
            Assert.Equal(expected, Fmt.Tokens(n));
        }

        [Fact]
        public void Fmt_CountdownFormatsCorrectly()
        {
            Assert.Equal("2d 4h", Fmt.Countdown(TimeSpan.FromDays(2) + TimeSpan.FromHours(4) + TimeSpan.FromMinutes(15)));
            Assert.Equal("3h 12m", Fmt.Countdown(TimeSpan.FromHours(3) + TimeSpan.FromMinutes(12)));
            Assert.Equal("45m", Fmt.Countdown(TimeSpan.FromMinutes(45)));
            Assert.Equal("<1m", Fmt.Countdown(TimeSpan.FromSeconds(30)));
            Assert.Equal("<1m", Fmt.Countdown(TimeSpan.FromSeconds(-10)));
        }

        [Theory]
        [InlineData(0.86, "86 %")]
        [InlineData(0.0, "0 %")]
        [InlineData(1.0, "100 %")]
        [InlineData(1.5, "100 %")]
        [InlineData(-0.2, "0 %")]
        public void Fmt_PercentFormatsAndClamps(double frac, string expected)
        {
            Assert.Equal(expected, Fmt.Percent(frac));
        }

        // ---- ModelNames ----

        [Theory]
        [InlineData("model_placeholder_m298", null, "gemini-3.7-flash-high", "Gemini 3.7 Flash (High)", ModelFamily.Gemini)]
        [InlineData("Gemini 3.7 Flash (High)", null, "gemini-3.7-flash-high", "Gemini 3.7 Flash (High)", ModelFamily.Gemini)]
        [InlineData("model_placeholder_m402", null, "claude-opus-5-5", "Claude Opus 5.5", ModelFamily.Claude)]
        [InlineData("model_placeholder_m35", null, "claude-sonnet-4-6", "Claude Sonnet 4.6", ModelFamily.Claude)]
        [InlineData("model_openai_gpt_oss_120b_medium", null, "gpt-oss-120b-medium", "GPT-OSS 120B (Medium)", ModelFamily.Gpt)]
        [InlineData(null, 342L, "gpt-oss-120b-medium", "GPT-OSS 120B (Medium)", ModelFamily.Gpt)]
        [InlineData("model_placeholder_m417", null, "gemini-4-argon", "Gemini 4 Argon", ModelFamily.Gemini)]
        [InlineData("gemini-neon", null, "gemini-neon", "Gemini Neon", ModelFamily.Gemini)]
        [InlineData("gemini-helium", null, "gemini-helium", "Gemini Helium", ModelFamily.Gemini)]
        [InlineData("gemini-carbon", null, "gemini-carbon", "Gemini Carbon", ModelFamily.Gemini)]
        [InlineData("gemini-hydrogen", null, "gemini-hydrogen", "Gemini Hydrogen", ModelFamily.Gemini)]
        [InlineData("model_placeholder_m999", null, "model_placeholder_m999", "Modelo m999", ModelFamily.Other)]
        [InlineData(null, 1298L, "gemini-3.7-flash-high", "Gemini 3.7 Flash (High)", ModelFamily.Gemini)]
        public void ModelNames_NormalizeDisplayFamily(
            string rawLabel,
            long? modelId,
            string expectedNorm,
            string expectedDisplay,
            ModelFamily expectedFamily)
        {
            string norm = ModelNames.Normalize(rawLabel, modelId);
            Assert.Equal(expectedNorm, norm);
            Assert.Equal(expectedDisplay, ModelNames.Display(norm));
            Assert.Equal(expectedFamily, ModelNames.FamilyOf(norm));
        }

        // ---- WeekWindow ----

        [Fact]
        public void WeekWindow_ComputesAllModes()
        {
            var now = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
            var reset = new DateTime(2026, 12, 29, 18, 0, 0, DateTimeKind.Utc);

            Assert.Equal(reset.AddDays(-7), WeekWindow.StartUtc(WeekMode.QuotaCycle, now, reset));
            Assert.Equal(now.AddDays(-7), WeekWindow.StartUtc(WeekMode.QuotaCycle, now, null));
            Assert.Equal(now.AddDays(-7), WeekWindow.StartUtc(WeekMode.Rolling7Days, now, reset));

            var mondayStartUtc = WeekWindow.StartUtc(WeekMode.CalendarWeekMonday, now, null);
            var mondayLocal = mondayStartUtc.ToLocalTime();
            Assert.Equal(DayOfWeek.Monday, mondayLocal.DayOfWeek);
            Assert.Equal(TimeSpan.Zero, mondayLocal.TimeOfDay);
            Assert.True(mondayStartUtc <= now);
            Assert.True((now - mondayStartUtc).TotalDays < 7.0);
        }

        // ---- QuotaParser ----

        [Fact]
        public void QuotaParser_ParsesCodexBarCliEnvelope()
        {
            string json = @"{
              ""conversation_id"": """",
              ""status"": ""SUCCESS"",
              ""response"": ""Synthetic quota report"",
              ""command"": {
                ""name"": ""usage"",
                ""data"": {
                  ""description"": ""Models share limits"",
                  ""groups"": [
                    {
                      ""name"": ""Gemini Models"",
                      ""buckets"": [
                        { ""id"": ""gemini-weekly"", ""name"": ""Weekly Limit Remaining"", ""window"": ""weekly"", ""remaining_fraction"": 0.86, ""reset_time"": ""2026-09-17T18:40:27Z"" },
                        { ""id"": ""gemini-5h"", ""name"": ""Five Hour Limit Remaining"", ""window"": ""5h"", ""remaining_fraction"": 0.95, ""reset_time"": ""2026-09-13T03:48:04Z"" }
                      ]
                    },
                    {
                      ""name"": ""Claude and GPT models"",
                      ""buckets"": [
                        { ""id"": ""3p-weekly"", ""name"": ""Weekly Limit Remaining"", ""window"": ""weekly"", ""remaining_fraction"": 0.89, ""reset_time"": ""2026-09-17T02:38:46Z"" },
                        { ""id"": ""3p-5h"", ""name"": ""Five Hour Limit Remaining"", ""window"": ""5h"", ""remaining_fraction"": 1.0, ""reset_time"": ""2026-09-13T05:29:19Z"" }
                      ]
                    },
                    {
                      ""name"": ""Gemini 4 Argon"",
                      ""buckets"": [
                        { ""id"": ""gemini-argon-wtu-weekly"", ""name"": ""Gemini 4 Argon Weekly Limit"", ""window"": ""weekly"", ""remaining_fraction"": 0.53, ""reset_time"": ""2026-10-23T10:24:14Z"" }
                      ]
                    }
                  ]
                }
              }
            }";

            var snap = QuotaParser.Parse(json);
            Assert.Equal(QuotaStatus.Ok, snap.Status);
            Assert.Equal(3, snap.Groups.Count);
            Assert.Equal(ModelFamily.Gemini, snap.Groups[0].Family);
            Assert.Equal(ModelFamily.Claude, snap.Groups[1].Family);
            Assert.Equal(ModelFamily.Gemini, snap.Groups[2].Family);
            Assert.Equal("Gemini 4 Argon", snap.Groups[2].Name);
            Assert.Equal(0.86, snap.Groups[0].Buckets[0].RemainingFraction.Value, 6);
            Assert.Equal(0.14, snap.Groups[0].Buckets[0].UsedFraction.Value, 6);
            Assert.Equal(new DateTime(2026, 9, 17, 2, 38, 46, DateTimeKind.Utc), snap.WeeklyResetUtc.Value);
        }

        [Fact]
        public void QuotaParser_ParsesCamelCaseDirectResponseSummaryAndOneof()
        {
            string direct = @"{ ""groups"": [{ ""displayName"": ""3p Models"", ""buckets"": [{ ""bucketId"": ""b1"", ""remaining"": { ""remainingFraction"": 0.42 } }] }] }";
            var s1 = QuotaParser.Parse(direct);
            Assert.Equal(QuotaStatus.Ok, s1.Status);
            Assert.Equal(ModelFamily.Claude, s1.Groups[0].Family);
            Assert.Equal(0.42, s1.Groups[0].Buckets[0].RemainingFraction.Value, 6);

            string response = @"{ ""response"": { ""groups"": [{ ""name"": ""Gemini"", ""buckets"": [{ ""id"": ""b2"", ""remaining"": { ""case"": ""remainingFraction"", ""value"": 0.77 } }] }] } }";
            var s2 = QuotaParser.Parse(response);
            Assert.Equal(QuotaStatus.Ok, s2.Status);
            Assert.Equal(0.77, s2.Groups[0].Buckets[0].RemainingFraction.Value, 6);

            string summary = @"{ ""summary"": { ""groups"": [{ ""name"": ""Other"", ""buckets"": [{ ""id"": ""b3"", ""remainingAmount"": 150 }] }] } }";
            var s3 = QuotaParser.Parse(summary);
            Assert.Equal(QuotaStatus.Ok, s3.Status);
            Assert.Equal(ModelFamily.Other, s3.Groups[0].Family);
            Assert.Equal(150.0, s3.Groups[0].Buckets[0].RemainingAmount.Value, 6);
        }

        [Fact]
        public void QuotaParser_OmittedZeroWithResetTimeBecomesZeroRemaining()
        {
            string json = @"{
              ""status"": ""SUCCESS"",
              ""command"": {
                ""name"": ""usage"",
                ""data"": {
                  ""groups"": [
                    {
                      ""name"": ""Gemini"",
                      ""buckets"": [
                        { ""id"": ""g-w"", ""window"": ""weekly"", ""reset_time"": ""2026-12-30T00:00:00Z"" }
                      ]
                    }
                  ]
                }
              }
            }";

            var snap = QuotaParser.Parse(json);
            Assert.Equal(QuotaStatus.Ok, snap.Status);
            Assert.Equal(0.0, snap.Groups[0].Buckets[0].RemainingFraction.Value, 6);
            Assert.Equal(1.0, snap.Groups[0].Buckets[0].UsedFraction.Value, 6);
        }

        [Theory]
        [InlineData("ERROR", "usage")]
        [InlineData("PENDING", "usage")]
        [InlineData("success", "usage")]
        [InlineData("SUCCESS", "models")]
        public void QuotaParser_RejectsBadStatusOrCommand(string status, string cmd)
        {
            string json = "{ \"status\": \"" + status + "\", \"command\": { \"name\": \"" + cmd + "\", \"data\": { \"groups\": [{ \"name\": \"Gemini\", \"buckets\": [{ \"id\": \"b\", \"remaining_fraction\": 0.5 }] }] } } }";
            var snap = QuotaParser.Parse(json);
            Assert.Equal(QuotaStatus.Error, snap.Status);
        }

        [Fact]
        public void QuotaParser_RejectsDisabledOrMissingFractionWithoutResetOrGarbage()
        {
            string noFraction = @"{ ""status"": ""SUCCESS"", ""command"": { ""name"": ""usage"", ""data"": { ""groups"": [{ ""name"": ""Gemini"", ""buckets"": [{ ""id"": ""b"" }] }] } } }";
            string disabled = @"{ ""status"": ""SUCCESS"", ""command"": { ""name"": ""usage"", ""data"": { ""groups"": [{ ""name"": ""Gemini"", ""buckets"": [{ ""id"": ""b"", ""disabled"": true, ""remaining_fraction"": 0.5 }] }] } } }";
            Assert.Equal(QuotaStatus.Error, QuotaParser.Parse(noFraction).Status);
            Assert.Equal(QuotaStatus.Error, QuotaParser.Parse(disabled).Status);
            Assert.Equal(QuotaStatus.Error, QuotaParser.Parse("not-json!!!").Status);
            Assert.Equal(QuotaStatus.Error, QuotaParser.Parse("").Status);
            Assert.Equal(QuotaStatus.Error, QuotaParser.Parse(null).Status);
        }

        // ---- SettingsStore ----

        [Fact]
        public void SettingsStore_RoundTripsClampsAndHandlesCorruptJson()
        {
            using (var tmp = new TempDir())
            {
                string prevDir = SettingsStore.Dir;
                try
                {
                    SettingsStore.Dir = tmp.Path;

                    // Missing file => defaults
                    var def = SettingsStore.Load();
                    Assert.Equal(30, def.QuotaRefreshSeconds);
                    Assert.Equal(2, def.RealtimePollSeconds);
                    Assert.True(def.ShowProjectActivity);

                    // Round-trip
                    var custom = new AppSettings
                    {
                        QuotaRefreshSeconds = 120,
                        RealtimePollSeconds = 5,
                        ShowProjectActivity = false,
                        WeekMode = WeekMode.CalendarWeekMonday,
                        Hotkey = HotkeyMode.CtrlPlus,
                        SwallowHotkey = true,
                        OverlayX = 100,
                        OverlayY = 200,
                        OpacityPercent = 80,
                        ScalePercent = 115,
                        AgyPath = "/tmp/agy",
                        ExtraHistoryRoots = new List<string> { "/a/b", "/c/d" },
                    };
                    SettingsStore.Save(custom);
                    var loaded = SettingsStore.Load();
                    Assert.Equal(120, loaded.QuotaRefreshSeconds);
                    Assert.Equal(5, loaded.RealtimePollSeconds);
                    Assert.False(loaded.ShowProjectActivity);
                    Assert.Equal(WeekMode.CalendarWeekMonday, loaded.WeekMode);
                    Assert.Equal(HotkeyMode.CtrlPlus, loaded.Hotkey);
                    Assert.True(loaded.SwallowHotkey);
                    Assert.Equal(100, loaded.OverlayX);
                    Assert.Equal(200, loaded.OverlayY);
                    Assert.Equal(80, loaded.OpacityPercent);
                    Assert.Equal(115, loaded.ScalePercent);
                    Assert.Equal("/tmp/agy", loaded.AgyPath);
                    Assert.Equal(2, loaded.ExtraHistoryRoots.Count);

                    // Out-of-range values clamped on load
                    File.WriteAllText(Path.Combine(tmp.Path, "settings.json"),
                        "{\"QuotaRefreshSeconds\":5,\"RealtimePollSeconds\":0,\"OpacityPercent\":10,\"ScalePercent\":999,\"OverlayWidth\":1200,\"OverlayX\":-400,\"OverlayY\":-50,\"HasSavedPosition\":true,\"Minimized\":true,\"AutoCheckUpdates\":false,\"UpdateFeedUrl\":\"https://example.com/u.json\"}");
                    var clamped = SettingsStore.Load();
                    Assert.Equal(15, clamped.QuotaRefreshSeconds);
                    Assert.Equal(1, clamped.RealtimePollSeconds);
                    Assert.Equal(40, clamped.OpacityPercent);
                    Assert.Equal(180, clamped.ScalePercent);
                    Assert.Equal(680, clamped.OverlayWidth);
                    Assert.Equal(-400, clamped.OverlayX);
                    Assert.Equal(-50, clamped.OverlayY);
                    Assert.True(clamped.HasSavedPosition);
                    Assert.True(clamped.Minimized);
                    Assert.False(clamped.AutoCheckUpdates);
                    Assert.Equal("https://example.com/u.json", clamped.UpdateFeedUrl);

                    // Corrupt JSON => defaults (no throw)
                    File.WriteAllText(Path.Combine(tmp.Path, "settings.json"), "{corrupt!!!");
                    var fallback = SettingsStore.Load();
                    Assert.Equal(30, fallback.QuotaRefreshSeconds);
                    Assert.Equal(2, fallback.RealtimePollSeconds);
                    Assert.True(fallback.ShowProjectActivity);
                    Assert.Equal(92, fallback.OpacityPercent);
                }
                finally
                {
                    SettingsStore.Dir = prevDir;
                }
            }
        }
    }
}
