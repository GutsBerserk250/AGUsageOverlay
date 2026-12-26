using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AgUsage.Core;
using Xunit;

namespace AgUsage.Tests
{
    public class ProviderAndEngineTests
    {
        private static string CreateScript(TempDir tmp, string name, string body)
        {
            string path = Path.Combine(tmp.Path, name);
            File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
            // chmod +x
            var proc = System.Diagnostics.Process.Start("/bin/chmod", "+x \"" + path + "\"");
            proc.WaitForExit();
            return path;
        }

        [Fact]
        public async Task AgyProvider_SuccessParsesQuotaAndDisablesAutoUpdate()
        {
            using (var tmp = new TempDir())
            {
                string script = CreateScript(tmp, "agy-ok",
                    "if [ \"$AGY_CLI_DISABLE_AUTO_UPDATE\" != \"true\" ]; then echo 'missing guard' >&2; exit 9; fi\n" +
                    "if [ \"$1\" != \"usage\" ] || [ \"$2\" != \"--json\" ]; then echo 'bad args' >&2; exit 8; fi\n" +
                    "cat <<'EOF'\n" +
                    "{\"status\":\"SUCCESS\",\"command\":{\"name\":\"usage\",\"data\":{\"groups\":[{\"name\":\"Gemini Models\",\"buckets\":[{\"id\":\"gemini-weekly\",\"window\":\"weekly\",\"remaining_fraction\":0.75,\"reset_time\":\"2026-12-30T00:00:00Z\"}]}]}}}\n" +
                    "EOF");

                var provider = new AgyCliQuotaProvider(() => script);
                var snap = await provider.FetchAsync(CancellationToken.None);
                Assert.Equal(QuotaStatus.Ok, snap.Status);
                Assert.Equal(0.75, snap.Groups[0].Buckets[0].RemainingFraction.Value, 6);
                Assert.Equal(script, snap.CliPath);
            }
        }

        [Fact]
        public async Task AgyProvider_ClassifiesNotSignedInApiKeyAndCliTooOld()
        {
            using (var tmp = new TempDir())
            {
                string notSigned = CreateScript(tmp, "agy-auth", "echo 'Authentication required: please sign in' >&2; exit 1");
                string apiKey = CreateScript(tmp, "agy-apikey", "echo 'Quota unavailable with Gemini API key' >&2; exit 1");
                string tooOld = CreateScript(tmp, "agy-old", "echo 'unknown command: usage' >&2; exit 2");

                Assert.Equal(QuotaStatus.NotSignedIn, (await new AgyCliQuotaProvider(() => notSigned).FetchAsync(CancellationToken.None)).Status);
                Assert.Equal(QuotaStatus.ApiKeyMode, (await new AgyCliQuotaProvider(() => apiKey).FetchAsync(CancellationToken.None)).Status);
                Assert.Equal(QuotaStatus.CliTooOld, (await new AgyCliQuotaProvider(() => tooOld).FetchAsync(CancellationToken.None)).Status);
            }
        }

        [Fact]
        public async Task AgyProvider_TimesOutAndReturnsTimeoutStatus()
        {
            using (var tmp = new TempDir())
            {
                string hung = CreateScript(tmp, "agy-hang", "sleep 30");
                var provider = new AgyCliQuotaProvider(() => hung, TimeSpan.FromMilliseconds(400));
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var snap = await provider.FetchAsync(CancellationToken.None);
                sw.Stop();
                Assert.Equal(QuotaStatus.Timeout, snap.Status);
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10));
            }
        }

        [Fact]
        public async Task AgyProvider_RejectsOversizedStdout()
        {
            using (var tmp = new TempDir())
            {
                string huge = CreateScript(tmp, "agy-huge", "head -c 1200000 /dev/zero | tr '\\0' 'a'");
                var provider = new AgyCliQuotaProvider(() => huge, TimeSpan.FromSeconds(10));
                var snap = await provider.FetchAsync(CancellationToken.None);
                Assert.Equal(QuotaStatus.Error, snap.Status);
            }
        }

        [Fact]
        public async Task UsageEngine_RaisesStateChangedOnStartAndRefreshNow()
        {
            using (var tmp = new TempDir())
            {
                string convDir = Path.Combine(tmp.Path, ".gemini", "antigravity", "conversations");
                Directory.CreateDirectory(convDir);
                using (var db = TestSqliteDb.Open(Path.Combine(convDir, "s1.db")))
                {
                    db.InsertGen(1, ProtoFixtures.GeneratorBlob(
                        modelLabel: "model_placeholder_m298",
                        usageBlob: ProtoFixtures.ModelUsage(input: 500, visibleOut: 150, responseId: "eng-1"),
                        timestampUtc: DateTime.UtcNow.AddMinutes(-5)));
                }

                int fetchCount = 0;
                int stateChanges = 0;
                var gotOkQuota = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var gotTokens = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                var settings = new AppSettings { QuotaRefreshSeconds = 60, WeekMode = WeekMode.Rolling7Days };
                using (var engine = new UsageEngine(settings, tmp.Path, ct =>
                {
                    Interlocked.Increment(ref fetchCount);
                    return Task.FromResult(new QuotaSnapshot
                    {
                        Status = QuotaStatus.Ok,
                        FetchedUtc = DateTime.UtcNow,
                        Groups =
                        {
                            new QuotaGroup
                            {
                                Name = "Gemini Models",
                                Family = ModelFamily.Gemini,
                                Buckets =
                                {
                                    new QuotaBucket
                                    {
                                        Id = "gemini-weekly",
                                        Window = "weekly",
                                        RemainingFraction = 0.8,
                                        ResetTimeUtc = DateTime.UtcNow.AddDays(3),
                                    }
                                }
                            }
                        }
                    });
                }))
                {
                    engine.StateChanged += state =>
                    {
                        Interlocked.Increment(ref stateChanges);
                        if (state.Quota.Status == QuotaStatus.Ok)
                            gotOkQuota.TrySetResult(true);
                        if (state.Tokens.TotalTokens == 650)
                            gotTokens.TrySetResult(true);
                    };

                    engine.Start();

                    var completed = await Task.WhenAll(
                        Task.WhenAny(gotOkQuota.Task, Task.Delay(5000)),
                        Task.WhenAny(gotTokens.Task, Task.Delay(5000)));

                    Assert.True(gotOkQuota.Task.IsCompletedSuccessfully);
                    Assert.True(gotTokens.Task.IsCompletedSuccessfully);
                    Assert.True(stateChanges >= 2);
                    Assert.Equal(1, fetchCount);

                    // NotifyOverlayShown right after Start respects cooldown (still 1 fetch).
                    engine.NotifyOverlayShown();
                    await Task.Delay(250);
                    Assert.Equal(1, fetchCount);

                    // Manual RefreshNow forces an immediate refresh (2nd fetch) and raises StateChanged.
                    int before = stateChanges;
                    engine.RefreshNow();
                    await Task.Delay(500);
                    Assert.True(stateChanges > before);
                    Assert.Equal(2, fetchCount);
                }
            }
        }
    }
}
