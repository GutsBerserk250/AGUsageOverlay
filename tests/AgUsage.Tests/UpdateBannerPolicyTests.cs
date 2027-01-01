using System;
using System.IO;
using AgUsage.Core;
using Xunit;

namespace AgUsage.Tests
{
    [Collection("SettingsStore")]
    public sealed class UpdateBannerPolicyTests
    {
        [Theory]
        [InlineData(null, "")]
        [InlineData("", "")]
        [InlineData("   ", "")]
        [InlineData("v", "")]
        [InlineData("1.6.7", "1.6.7")]
        [InlineData("v1.6.7", "1.6.7")]
        [InlineData("V1.6.7", "1.6.7")]
        [InlineData("  V 1.5.0  ", "1.5.0")]
        [InlineData("v 1.6.10", "1.6.10")]
        [InlineData("version-bad", "version-bad")]
        public void NormalizeVersion_TrimsStripsPrefixAndHandlesEmpty(string raw, string expected)
        {
            Assert.Equal(expected, UpdateBannerPolicy.NormalizeVersion(raw));
        }

        [Fact]
        public void NormalizeVersion_TruncatesToMaxLength()
        {
            string longVersion = "v1.2." + new string('9', 50);
            string normalized = UpdateBannerPolicy.NormalizeVersion(longVersion);
            Assert.Equal(UpdateBannerPolicy.MaxVersionLength, normalized.Length);
            Assert.StartsWith("1.2.", normalized);
        }

        [Fact]
        public void AppInfo_TestedAgyVersionIsUpdatedAndAppVersionUnchanged()
        {
            Assert.Equal("1.6.7", AppInfo.TestedAgyVersion);
            Assert.Equal("1.4.1", AppInfo.AppVersion);
        }

        [Fact]
        public void Evaluate_NullInfo_ReturnsNone()
        {
            var decision = UpdateBannerPolicy.Evaluate(null, "1.4.1", "", "");
            Assert.False(decision.ShouldShow);
            Assert.Equal(UpdateBannerKind.None, decision.Kind);
            Assert.Equal("", decision.Version);
            Assert.Equal("", decision.Text);
        }

        [Fact]
        public void Evaluate_AgyLocalEqualsOfficial_HidesBannerEvenWhenFlagsSet()
        {
            var info = new UpdateInfo
            {
                LocalAgyVersion = "1.6.7",
                LatestAgyVersion = "1.6.7",
                AgyUpdateAvailable = true,
                NewerAgyThanTested = true,
            };

            var decision = UpdateBannerPolicy.Evaluate(info, "1.4.1", "", "");
            Assert.False(decision.ShouldShow);
            Assert.Equal(UpdateBannerKind.None, decision.Kind);
        }

        [Fact]
        public void Evaluate_AgyLocalGreaterThanOfficial_HidesBanner()
        {
            var info = new UpdateInfo
            {
                LocalAgyVersion = "1.6.8",
                LatestAgyVersion = "1.6.7",
                AgyUpdateAvailable = true,
            };

            var decision = UpdateBannerPolicy.Evaluate(info, "1.4.1", "", "");
            Assert.False(decision.ShouldShow);
            Assert.Equal(UpdateBannerKind.None, decision.Kind);
        }

        [Theory]
        [InlineData("1.6.6", "1.6.7", "1.6.7")]
        [InlineData("1.6.7", "1.6.10", "1.6.10")]
        [InlineData("v1.6.6", "V1.6.7", "1.6.7")]
        public void Evaluate_AgyLocalLessThanOfficial_ShowsBanner(string local, string latest, string expectedVersion)
        {
            var info = new UpdateInfo
            {
                LocalAgyVersion = local,
                LatestAgyVersion = latest,
            };

            var decision = UpdateBannerPolicy.Evaluate(info, "1.4.1", "", "");
            Assert.True(decision.ShouldShow);
            Assert.Equal(UpdateBannerKind.Agy, decision.Kind);
            Assert.Equal(expectedVersion, decision.Version);
            Assert.Contains("v" + expectedVersion, decision.Text);
        }

        [Theory]
        [InlineData("", "1.6.7")]
        [InlineData("   ", "1.6.7")]
        [InlineData(null, "1.6.7")]
        [InlineData("unknown", "1.6.7")]
        [InlineData("1.6.6", "")]
        [InlineData("1.6.6", "not-a-version")]
        public void Evaluate_AgyMissingOrUnparseable_HidesBanner(string local, string latest)
        {
            var info = new UpdateInfo
            {
                LocalAgyVersion = local,
                LatestAgyVersion = latest,
                AgyUpdateAvailable = true,
            };

            var decision = UpdateBannerPolicy.Evaluate(info, "1.4.1", "", "");
            Assert.False(decision.ShouldShow);
            Assert.Equal(UpdateBannerKind.None, decision.Kind);
        }

        [Fact]
        public void Evaluate_OverlayUpdateTakesPriorityOverAgy()
        {
            var info = new UpdateInfo
            {
                LatestOverlayVersion = "1.5.0",
                LocalAgyVersion = "1.6.6",
                LatestAgyVersion = "1.6.7",
            };

            var decision = UpdateBannerPolicy.Evaluate(info, "1.4.1", "", "");
            Assert.True(decision.ShouldShow);
            Assert.Equal(UpdateBannerKind.Overlay, decision.Kind);
            Assert.Equal("1.5.0", decision.Version);
            Assert.Contains("v1.5.0", decision.Text);
        }

        [Fact]
        public void Evaluate_StaleOrUnparseableOverlayVersion_IgnoredAndFallsBackToAgy()
        {
            var staleOverlay = new UpdateInfo
            {
                OverlayUpdateAvailable = true,
                LatestOverlayVersion = "1.3.0",
                LocalAgyVersion = "1.6.6",
                LatestAgyVersion = "1.6.7",
            };
            var decision = UpdateBannerPolicy.Evaluate(staleOverlay, "1.4.1", "", "");
            Assert.True(decision.ShouldShow);
            Assert.Equal(UpdateBannerKind.Agy, decision.Kind);
            Assert.Equal("1.6.7", decision.Version);

            var badOverlay = new UpdateInfo
            {
                OverlayUpdateAvailable = true,
                LatestOverlayVersion = "garbage 1.9.0",
            };
            Assert.False(UpdateBannerPolicy.Evaluate(badOverlay, "1.4.1", "", "").ShouldShow);
            Assert.False(UpdateBannerPolicy.Evaluate(
                new UpdateInfo { LatestOverlayVersion = "1.5.0" }, "", "", "").ShouldShow);
        }

        [Fact]
        public void Evaluate_DismissedAgyWithPrefixHidesSameVersionButShowsNewer()
        {
            var same = new UpdateInfo
            {
                LocalAgyVersion = "1.6.6",
                LatestAgyVersion = "1.6.7",
            };
            var hidden = UpdateBannerPolicy.Evaluate(same, "1.4.1", "", "v1.6.7");
            Assert.False(hidden.ShouldShow);

            var newer = new UpdateInfo
            {
                LocalAgyVersion = "1.6.6",
                LatestAgyVersion = "1.6.8",
            };
            var shown = UpdateBannerPolicy.Evaluate(newer, "1.4.1", "", "v1.6.7");
            Assert.True(shown.ShouldShow);
            Assert.Equal(UpdateBannerKind.Agy, shown.Kind);
            Assert.Equal("1.6.8", shown.Version);
        }

        [Fact]
        public void Evaluate_DismissalsAreIndependentBetweenOverlayAndAgy()
        {
            var info = new UpdateInfo
            {
                LatestOverlayVersion = "1.5.0",
                LocalAgyVersion = "1.6.6",
                LatestAgyVersion = "1.6.7",
            };

            // Dismissing Agy does not hide Overlay
            var d1 = UpdateBannerPolicy.Evaluate(info, "1.4.1", "", "v1.6.7");
            Assert.True(d1.ShouldShow);
            Assert.Equal(UpdateBannerKind.Overlay, d1.Kind);
            Assert.Equal("1.5.0", d1.Version);

            // Dismissing Overlay lets pending Agy show
            var d2 = UpdateBannerPolicy.Evaluate(info, "1.4.1", "v1.5.0", "");
            Assert.True(d2.ShouldShow);
            Assert.Equal(UpdateBannerKind.Agy, d2.Kind);
            Assert.Equal("1.6.7", d2.Version);

            // Dismissing both hides banner completely
            var d3 = UpdateBannerPolicy.Evaluate(info, "1.4.1", "v1.5.0", "1.6.7");
            Assert.False(d3.ShouldShow);
            Assert.Equal(UpdateBannerKind.None, d3.Kind);
        }

        [Fact]
        public void SettingsStore_LegacyAndInvalidDismissedUpdateVersions_AreBackwardsCompatibleAndNormalized()
        {
            using (var tmp = new TempDir())
            {
                string prevDir = SettingsStore.Dir;
                try
                {
                    SettingsStore.Dir = tmp.Path;
                    string path = Path.Combine(tmp.Path, "settings.json");

                    // Legacy v1.4.0 / v1.4.1 settings JSON without dismissed update keys
                    File.WriteAllText(path, "{\"QuotaRefreshSeconds\":30,\"ScalePercent\":100,\"Compact\":false}");
                    var legacy = SettingsStore.Load();
                    Assert.Equal("", legacy.DismissedOverlayUpdateVersion);
                    Assert.Equal("", legacy.DismissedAgyUpdateVersion);

                    // Non-string values fall back to empty string
                    File.WriteAllText(path, "{\"DismissedOverlayUpdateVersion\":123,\"DismissedAgyUpdateVersion\":true}");
                    var badTypes = SettingsStore.Load();
                    Assert.Equal("", badTypes.DismissedOverlayUpdateVersion);
                    Assert.Equal("", badTypes.DismissedAgyUpdateVersion);

                    File.WriteAllText(path, "{\"DismissedOverlayUpdateVersion\":[\"1.5.0\"],\"DismissedAgyUpdateVersion\":null}");
                    var badTypes2 = SettingsStore.Load();
                    Assert.Equal("", badTypes2.DismissedOverlayUpdateVersion);
                    Assert.Equal("", badTypes2.DismissedAgyUpdateVersion);

                    // Save & Load normalize prefix/whitespace and clamp max length
                    string longOverlay = "v1.5." + new string('8', 40);
                    var toSave = new AppSettings
                    {
                        DismissedOverlayUpdateVersion = longOverlay,
                        DismissedAgyUpdateVersion = "  v1.6.7  ",
                    };
                    SettingsStore.Save(toSave);

                    var loaded = SettingsStore.Load();
                    Assert.Equal(UpdateBannerPolicy.MaxVersionLength, loaded.DismissedOverlayUpdateVersion.Length);
                    Assert.StartsWith("1.5.", loaded.DismissedOverlayUpdateVersion);
                    Assert.Equal("1.6.7", loaded.DismissedAgyUpdateVersion);
                }
                finally
                {
                    SettingsStore.Dir = prevDir;
                }
            }
        }
    }
}
