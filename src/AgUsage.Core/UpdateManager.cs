using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AgUsage.Core
{
    public sealed class OfficialReleasesSnapshot
    {
        public string CliVersion { get; set; } = "";
        public string AppVersion { get; set; } = "";
        public string LatestModel { get; set; } = "";
    }

    public sealed class OverlayFeedSnapshot
    {
        public string Version { get; set; } = "";
        public string InstallerUrl { get; set; } = "";
        public string Sha256 { get; set; } = "";
        public string ReleaseNotes { get; set; } = "";
        public Dictionary<string, string> ModelAliases { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Checks official Google Antigravity releases (antigravity.google/api/releases.json),
    /// detects local agy CLI version, and supports secure HTTPS + SHA-256 self-updates
    /// from either a custom update_manifest.json or GitHub Releases API, plus local .exe updates.
    /// </summary>
    public static class UpdateManager
    {
        private const int MaxJsonBytes = 512 * 1024;
        private const long MaxInstallerBytes = 50L * 1024 * 1024;
        private static readonly Regex SemVerRegex = new Regex(@"(?:^|[^0-9])v?(\d+\.\d+(?:\.\d+)?)(?:[-+][0-9A-Za-z\.\-]+)?", RegexOptions.Compiled);
        private static readonly Regex Sha256Regex = new Regex(@"\b([0-9a-fA-F]{64})\b", RegexOptions.Compiled);

        public static void EnsureTls12()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch
            {
                // Ignore if runtime already forces modern TLS.
            }
        }

        public static string ExtractSemVer(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "";
            var m = SemVerRegex.Match(raw.Trim());
            return m.Success ? m.Groups[1].Value : "";
        }

        /// <summary>
        /// Compares dotted numeric versions (e.g. "1.10.0" > "1.2.0").
        /// Returns &lt;0 if a &lt; b, 0 if equal, &gt;0 if a &gt; b.
        /// </summary>
        public static int CompareVersions(string a, string b)
        {
            int[] pa = ParseVersionParts(a);
            int[] pb = ParseVersionParts(b);
            int max = Math.Max(pa.Length, pb.Length);
            for (int i = 0; i < max; i++)
            {
                int va = i < pa.Length ? pa[i] : 0;
                int vb = i < pb.Length ? pb[i] : 0;
                if (va != vb)
                    return va < vb ? -1 : 1;
            }
            return 0;
        }

        private static int[] ParseVersionParts(string v)
        {
            string sv = ExtractSemVer(v);
            if (string.IsNullOrEmpty(sv))
                return new int[0];
            string[] split = sv.Split('.');
            int[] parts = new int[split.Length];
            for (int i = 0; i < split.Length; i++)
            {
                int n;
                if (int.TryParse(split[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
                    parts[i] = n;
            }
            return parts;
        }

        public static bool IsSafeHttpsUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return false;
            Uri uri;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri))
                return false;
            return string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                   !string.IsNullOrWhiteSpace(uri.Host);
        }

        public static OfficialReleasesSnapshot ParseOfficialReleasesJson(string json)
        {
            var snap = new OfficialReleasesSnapshot();
            if (string.IsNullOrWhiteSpace(json))
                return snap;

            try
            {
                var root = Json.Parse(json) as Dictionary<string, object>;
                if (root == null) return snap;

                var latest = GetDict(root, "latest");
                if (latest == null) return snap;

                var cli = GetDict(latest, "cli");
                if (cli != null) snap.CliVersion = ExtractSemVer(GetStr(cli, "version"));

                var hub = GetDict(latest, "hub");
                if (hub != null) snap.AppVersion = ExtractSemVer(GetStr(hub, "version"));

                var models = GetDict(latest, "models");
                if (models != null) snap.LatestModel = GetStr(models, "version");
            }
            catch
            {
                // Return partial/empty snapshot on malformed JSON.
            }

            return snap;
        }

        /// <summary>
        /// Parses either a custom update_manifest.json or a GitHub Releases API payload.
        /// </summary>
        public static OverlayFeedSnapshot ParseUpdateFeedJson(string json)
        {
            var snap = new OverlayFeedSnapshot();
            if (string.IsNullOrWhiteSpace(json))
                return snap;

            try
            {
                var root = Json.Parse(json) as Dictionary<string, object>;
                if (root == null) return snap;

                // Custom manifest format
                string version = GetStr(root, "version");
                if (string.IsNullOrEmpty(version))
                    version = GetStr(root, "tag_name"); // GitHub Releases API
                snap.Version = ExtractSemVer(version);

                string url = GetStr(root, "installer_url");
                if (string.IsNullOrEmpty(url)) url = GetStr(root, "installerUrl");
                if (string.IsNullOrEmpty(url)) url = GetStr(root, "download_url");
                if (string.IsNullOrEmpty(url)) url = GetStr(root, "url");

                string sha = GetStr(root, "sha256");
                string notes = GetStr(root, "notes");
                if (string.IsNullOrEmpty(notes)) notes = GetStr(root, "release_notes");
                if (string.IsNullOrEmpty(notes)) notes = GetStr(root, "body"); // GitHub Releases API

                // GitHub Releases assets[] lookup
                object assetsObj;
                if (string.IsNullOrEmpty(url) && root.TryGetValue("assets", out assetsObj) && assetsObj is List<object>)
                {
                    var assets = (List<object>)assetsObj;
                    string fallbackExe = "";
                    for (int i = 0; i < assets.Count; i++)
                    {
                        var asset = assets[i] as Dictionary<string, object>;
                        if (asset == null) continue;
                        string name = GetStr(asset, "name");
                        string dl = GetStr(asset, "browser_download_url");
                        if (string.IsNullOrEmpty(dl) || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (name.IndexOf("Setup", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            url = dl;
                            break;
                        }
                        if (string.IsNullOrEmpty(fallbackExe))
                            fallbackExe = dl;
                    }
                    if (string.IsNullOrEmpty(url))
                        url = fallbackExe;
                }

                if (string.IsNullOrEmpty(sha) && !string.IsNullOrEmpty(notes))
                {
                    var m = Sha256Regex.Match(notes);
                    if (m.Success)
                        sha = m.Groups[1].Value.ToLowerInvariant();
                }

                snap.InstallerUrl = IsSafeHttpsUrl(url) ? url.Trim() : "";
                snap.Sha256 = (sha ?? "").Trim().ToLowerInvariant();
                snap.ReleaseNotes = Truncate(notes ?? "", 500);

                var aliasesDict = GetDict(root, "model_aliases") ?? GetDict(root, "modelAliases");
                if (aliasesDict != null)
                {
                    foreach (var kv in aliasesDict)
                    {
                        var val = kv.Value as string;
                        if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(val))
                            snap.ModelAliases[kv.Key.Trim()] = val.Trim();
                    }
                }
            }
            catch
            {
                // Return empty snapshot on malformed payload.
            }

            return snap;
        }

        public static Task<string> GetLocalAgyVersionAsync(string agyPathOverride, CancellationToken ct)
        {
            return Task.Run(() =>
            {
                string cliPath = AgyCliQuotaProvider.Locate(agyPathOverride);
                if (string.IsNullOrEmpty(cliPath))
                    return "";

                Process proc = null;
                try
                {
                    bool isBatch = cliPath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
                                   cliPath.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
                    string fileName = isBatch ? (Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe") : cliPath;
                    string arguments = isBatch ? "/d /s /c \"\"" + cliPath + "\" --version\"" : "--version";

                    var psi = new ProcessStartInfo
                    {
                        FileName = fileName,
                        Arguments = arguments,
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        RedirectStandardInput = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        StandardErrorEncoding = Encoding.UTF8,
                    };
                    psi.EnvironmentVariables["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";

                    proc = new Process { StartInfo = psi };
                    if (!proc.Start())
                        return "";
                    try { proc.StandardInput.Close(); } catch { }

                    var outTask = Task.Run(() =>
                    {
                        try { return proc.StandardOutput.ReadToEnd(); } catch { return ""; }
                    });
                    var errTask = Task.Run(() =>
                    {
                        try { return proc.StandardError.ReadToEnd(); } catch { return ""; }
                    });

                    if (!proc.WaitForExit(5000))
                    {
                        try { proc.Kill(); } catch { }
                        return "";
                    }

                    string stdout = outTask.Wait(1000) ? outTask.Result : "";
                    string stderr = errTask.Wait(1000) ? errTask.Result : "";
                    string ver = ExtractSemVer(stdout);
                    if (string.IsNullOrEmpty(ver))
                        ver = ExtractSemVer(stderr);
                    return ver;
                }
                catch
                {
                    return "";
                }
                finally
                {
                    if (proc != null)
                    {
                        try { proc.Dispose(); } catch { }
                    }
                }
            }, ct);
        }

        public static async Task<UpdateInfo> CheckForUpdatesAsync(
            string currentAppVersion,
            string agyPathOverride,
            string updateFeedUrl,
            CancellationToken ct)
        {
            EnsureTls12();
            var info = new UpdateInfo
            {
                CheckedUtc = DateTime.UtcNow,
            };

            var errors = new List<string>();

            // 1. Local agy --version
            try
            {
                info.LocalAgyVersion = await GetLocalAgyVersionAsync(agyPathOverride, ct).ConfigureAwait(false);
            }
            catch { }

            // 2. Official Antigravity releases.json
            try
            {
                string officialJson = await DownloadStringAsync(AppInfo.OfficialReleasesUrl, 12000, ct).ConfigureAwait(false);
                var rel = ParseOfficialReleasesJson(officialJson);
                info.LatestAgyVersion = rel.CliVersion;
                info.LatestAppVersion = rel.AppVersion;
                info.LatestModelRelease = rel.LatestModel;

                if (!string.IsNullOrEmpty(info.LocalAgyVersion) &&
                    !string.IsNullOrEmpty(info.LatestAgyVersion) &&
                    CompareVersions(info.LatestAgyVersion, info.LocalAgyVersion) > 0)
                {
                    info.AgyUpdateAvailable = true;
                }

                if (!string.IsNullOrEmpty(info.LatestAgyVersion) &&
                    CompareVersions(info.LatestAgyVersion, AppInfo.TestedAgyVersion) > 0)
                {
                    info.NewerAgyThanTested = true;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                errors.Add("No se pudo consultar antigravity.google/api/releases.json.");
            }

            // 3. Optional Overlay update feed (custom manifest or GitHub Releases API)
            if (!string.IsNullOrWhiteSpace(updateFeedUrl))
            {
                if (!IsSafeHttpsUrl(updateFeedUrl))
                {
                    errors.Add("La URL del feed de actualizaciones debe usar HTTPS.");
                }
                else
                {
                    try
                    {
                        string feedJson = await DownloadStringAsync(updateFeedUrl.Trim(), 12000, ct).ConfigureAwait(false);
                        var feed = ParseUpdateFeedJson(feedJson);

                        if (feed.ModelAliases.Count > 0)
                        {
                            ModelNames.LoadDynamicAliases(feed.ModelAliases);
                            SaveModelAliasesToDisk(feed.ModelAliases);
                        }

                        if (!string.IsNullOrEmpty(feed.Version))
                        {
                            info.LatestOverlayVersion = feed.Version;
                            info.OverlayInstallerUrl = feed.InstallerUrl;
                            info.OverlaySha256 = feed.Sha256;
                            info.OverlayReleaseNotes = feed.ReleaseNotes;
                            if (CompareVersions(feed.Version, currentAppVersion) > 0)
                            {
                                info.OverlayUpdateAvailable = true;
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch
                    {
                        errors.Add("No se pudo leer el feed de actualizaciones del Overlay.");
                    }
                }
            }

            if (errors.Count > 0)
                info.Error = string.Join(" ", errors);

            return info;
        }

        public static async Task<string> DownloadAndVerifyInstallerAsync(
            string installerUrl,
            string expectedSha256,
            Action<int> onProgressPercent,
            CancellationToken ct)
        {
            EnsureTls12();
            if (!IsSafeHttpsUrl(installerUrl))
                throw new InvalidOperationException("Solo se permiten descargas mediante HTTPS.");

            string updateDir = Path.Combine(Path.GetTempPath(), "AGUsageOverlay_Update");
            Directory.CreateDirectory(updateDir);
            string destPath = Path.Combine(updateDir, "AGUsageOverlay_Setup_update.exe");
            string tmpPath = destPath + ".part";

            try
            {
                var req = CreateRequest(installerUrl.Trim(), 30000);
                using (var reg = ct.Register(() => { try { req.Abort(); } catch { } }))
                using (var resp = (HttpWebResponse)await req.GetResponseAsync().ConfigureAwait(false))
                {
                    if (resp.StatusCode != HttpStatusCode.OK)
                        throw new InvalidOperationException("El servidor respondió HTTP " + (int)resp.StatusCode + ".");

                    long total = resp.ContentLength;
                    if (total > MaxInstallerBytes)
                        throw new InvalidOperationException("El instalador supera el tamaño máximo permitido (50 MB).");

                    using (var net = resp.GetResponseStream())
                    using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        byte[] buf = new byte[16384];
                        long written = 0;
                        int lastPct = -1;
                        int read;
                        while ((read = await net.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
                        {
                            written += read;
                            if (written > MaxInstallerBytes)
                                throw new InvalidOperationException("La descarga superó el límite de 50 MB.");
                            fs.Write(buf, 0, read);
                            if (total > 0 && onProgressPercent != null)
                            {
                                int pct = (int)Math.Min(100, (written * 100L) / total);
                                if (pct != lastPct)
                                {
                                    lastPct = pct;
                                    try { onProgressPercent(pct); } catch { }
                                }
                            }
                        }
                    }
                }

                if (!IsValidPeExecutable(tmpPath))
                    throw new InvalidOperationException("El archivo descargado no es un ejecutable de Windows (.exe) válido.");

                string actualSha = ComputeSha256Hex(tmpPath);
                if (!string.IsNullOrWhiteSpace(expectedSha256))
                {
                    string expected = expectedSha256.Trim().ToLowerInvariant();
                    if (!string.Equals(actualSha, expected, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("La verificación SHA-256 falló. Descarga cancelada por seguridad.");
                }

                if (File.Exists(destPath)) File.Delete(destPath);
                File.Move(tmpPath, destPath);
                return destPath;
            }
            catch
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                throw;
            }
        }

        public static bool IsValidPeExecutable(string filePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                    return false;
                var fi = new FileInfo(filePath);
                if (fi.Length < 4096)
                    return false;
                using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    int b0 = fs.ReadByte();
                    int b1 = fs.ReadByte();
                    return b0 == 'M' && b1 == 'Z';
                }
            }
            catch
            {
                return false;
            }
        }

        public static string ComputeSha256Hex(string filePath)
        {
            using (var sha = SHA256.Create())
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                byte[] hash = sha.ComputeHash(fs);
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                    sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        /// <summary>
        /// Launches the downloaded or local NSIS installer.
        /// In silent mode, chains relaunch of the installed AGUsageOverlay.exe after /S finishes.
        /// </summary>
        public static void LaunchInstaller(string installerPath, bool silent)
        {
            if (!IsValidPeExecutable(installerPath))
                throw new InvalidOperationException("El archivo seleccionado no es un instalador .exe válido.");

            if (silent)
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string installedExe = Path.Combine(localAppData, "Programs", "AGUsageOverlay", "AGUsageOverlay.exe");
                string comspec = Environment.GetEnvironmentVariable("COMSPEC");
                if (string.IsNullOrEmpty(comspec)) comspec = "cmd.exe";

                string cmdArgs = "/c \"\"" + installerPath + "\" /S && if exist \"" + installedExe + "\" start \"\" \"" + installedExe + "\"\"";
                Process.Start(new ProcessStartInfo
                {
                    FileName = comspec,
                    Arguments = cmdArgs,
                    CreateNoWindow = true,
                    UseShellExecute = false,
                });
            }
            else
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = installerPath,
                    UseShellExecute = true,
                });
            }
        }

        private static async Task<string> DownloadStringAsync(string url, int timeoutMs, CancellationToken ct)
        {
            var req = CreateRequest(url, timeoutMs);
            using (var reg = ct.Register(() => { try { req.Abort(); } catch { } }))
            using (var resp = (HttpWebResponse)await req.GetResponseAsync().ConfigureAwait(false))
            {
                if (resp.StatusCode != HttpStatusCode.OK)
                    throw new InvalidOperationException("HTTP " + (int)resp.StatusCode);

                using (var s = resp.GetResponseStream())
                using (var ms = new MemoryStream())
                {
                    byte[] buf = new byte[8192];
                    int read;
                    while ((read = await s.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
                    {
                        if (ms.Length + read > MaxJsonBytes)
                            throw new InvalidOperationException("Respuesta JSON demasiado grande.");
                        ms.Write(buf, 0, read);
                    }
                    return Encoding.UTF8.GetString(ms.ToArray());
                }
            }
        }

        private static HttpWebRequest CreateRequest(string url, int timeoutMs)
        {
#pragma warning disable SYSLIB0014
            var req = (HttpWebRequest)WebRequest.Create(url);
#pragma warning restore SYSLIB0014
            req.Method = "GET";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AllowAutoRedirect = true;
            req.MaximumAutomaticRedirections = 5;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            req.UserAgent = "AGUsageOverlay/" + AppInfo.AppVersion;
            req.Accept = "application/json, */*";
            return req;
        }

        private static void SaveModelAliasesToDisk(Dictionary<string, string> aliases)
        {
            try
            {
                Directory.CreateDirectory(SettingsStore.Dir);
                var obj = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var kv in aliases)
                    obj[kv.Key] = kv.Value;
                string path = Path.Combine(SettingsStore.Dir, "model_aliases.json");
                File.WriteAllText(path, Json.Serialize(obj), new UTF8Encoding(false));
            }
            catch
            {
                // Non-fatal.
            }
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v as Dictionary<string, object> : null;
        }

        private static string GetStr(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? (v as string ?? "") : "";
        }

        private static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Trim();
            return s.Length <= max ? s : s.Substring(0, max - 1) + "…";
        }
    }
}
