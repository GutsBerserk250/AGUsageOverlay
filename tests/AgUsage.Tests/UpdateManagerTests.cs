using System;
using System.Collections.Generic;
using System.IO;
using AgUsage.Core;
using Xunit;

namespace AgUsage.Tests
{
    public sealed class UpdateManagerTests
    {
        [Theory]
        [InlineData("1.0.0", "1.0.0", 0)]
        [InlineData("1.1.0", "1.0.1", 1)]
        [InlineData("1.2.0", "1.10.0", -1)]
        [InlineData("v1.5.30", "1.5.22", 1)]
        [InlineData("2.0", "1.99.9", 1)]
        public void CompareVersions_HandlesSemVer(string a, string b, int expectedSign)
        {
            int cmp = UpdateManager.CompareVersions(a, b);
            Assert.Equal(expectedSign, Math.Sign(cmp));
        }

        [Fact]
        public void ParseOfficialReleasesJson_ExtractsCliAppAndModels()
        {
            const string json = @"{
                ""latest"": {
                    ""hub"": { ""version"": ""2.43.1"", ""date"": ""2026-12-24"" },
                    ""cli"": { ""version"": ""1.5.30"", ""date"": ""2026-12-12"" },
                    ""models"": { ""version"": ""gemini-helium"" }
                }
            }";

            var snap = UpdateManager.ParseOfficialReleasesJson(json);
            Assert.Equal("1.5.30", snap.CliVersion);
            Assert.Equal("2.43.1", snap.AppVersion);
            Assert.Equal("gemini-helium", snap.LatestModel);
        }

        [Fact]
        public void ParseUpdateFeedJson_SupportsCustomManifestAndModelAliases()
        {
            string sha = new string('a', 64);
            string json = @"{
                ""version"": ""1.2.0"",
                ""installer_url"": ""https://example.com/AGUsageOverlay_Setup_1.2.0.exe"",
                ""sha256"": """ + sha + @""",
                ""notes"": ""Soporte para Antigravity 2.45"",
                ""model_aliases"": { ""model_placeholder_m999"": ""gemini-5-nova"" }
            }";

            var snap = UpdateManager.ParseUpdateFeedJson(json);
            Assert.Equal("1.2.0", snap.Version);
            Assert.Equal("https://example.com/AGUsageOverlay_Setup_1.2.0.exe", snap.InstallerUrl);
            Assert.Equal(sha, snap.Sha256);
            Assert.Equal("Soporte para Antigravity 2.45", snap.ReleaseNotes);
            Assert.Equal("gemini-5-nova", snap.ModelAliases["model_placeholder_m999"]);
        }

        [Fact]
        public void ParseUpdateFeedJson_SupportsGitHubReleasesApiAndRejectsHttp()
        {
            string sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
            string ghJson = @"{
                ""tag_name"": ""v1.3.0"",
                ""body"": ""Release notes\nSHA-256: " + sha + @""",
                ""assets"": [
                    { ""name"": ""AGUsageOverlay.exe"", ""browser_download_url"": ""https://github.com/u/r/releases/download/v1.3.0/AGUsageOverlay.exe"" },
                    { ""name"": ""AGUsageOverlay_Setup_1.3.0.exe"", ""browser_download_url"": ""https://github.com/u/r/releases/download/v1.3.0/AGUsageOverlay_Setup_1.3.0.exe"" }
                ]
            }";

            var snap = UpdateManager.ParseUpdateFeedJson(ghJson);
            Assert.Equal("1.3.0", snap.Version);
            Assert.EndsWith("AGUsageOverlay_Setup_1.3.0.exe", snap.InstallerUrl);
            Assert.Equal(sha, snap.Sha256);

            // Non-HTTPS URLs must be rejected
            var insecure = UpdateManager.ParseUpdateFeedJson(@"{""version"":""1.4.0"",""installer_url"":""http://evil.example/setup.exe""}");
            Assert.Equal("", insecure.InstallerUrl);
        }

        [Fact]
        public void ModelNames_DynamicAliasesResolveNewPlaceholders()
        {
            try
            {
                ModelNames.LoadDynamicAliases(new Dictionary<string, string>
                {
                    { "model_placeholder_m888", "gemini-4-nova" }
                });
                Assert.Equal("gemini-4-nova", ModelNames.Normalize("model_placeholder_m888", null));
                Assert.Equal(ModelFamily.Gemini, ModelNames.FamilyOf("gemini-4-nova"));
            }
            finally
            {
                ModelNames.LoadDynamicAliases(null);
            }
        }

        [Fact]
        public void PeValidationAndSha256_WorkCorrectly()
        {
            using (var tmp = new TempDir())
            {
                string badFile = Path.Combine(tmp.Path, "bad.exe");
                File.WriteAllText(badFile, "not a pe");
                Assert.False(UpdateManager.IsValidPeExecutable(badFile));

                string goodFile = Path.Combine(tmp.Path, "good.exe");
                byte[] bytes = new byte[8192];
                bytes[0] = (byte)'M';
                bytes[1] = (byte)'Z';
                File.WriteAllBytes(goodFile, bytes);

                Assert.True(UpdateManager.IsValidPeExecutable(goodFile));
                string sha = UpdateManager.ComputeSha256Hex(goodFile);
                Assert.Equal(64, sha.Length);
            }
        }
    }
}
