using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AgUsage.Core
{
    /// <summary>
    /// Runs `agy usage --json` safely with timeout, process-tree kill, 1 MiB stdout cap,
    /// disabled auto-update, private working directory, and error classification.
    /// </summary>
    public sealed class AgyCliQuotaProvider
    {
        private const int MaxStdoutBytes = 1024 * 1024;
        private const int MaxStderrBytes = 64 * 1024;
        private const int MaxSanitizedErrorLen = 160;

        private readonly Func<string> _agyPathOverride;
        public TimeSpan Timeout { get; set; }

        public AgyCliQuotaProvider(Func<string> agyPathOverride)
            : this(agyPathOverride, TimeSpan.FromSeconds(90))
        {
        }

        public AgyCliQuotaProvider(Func<string> agyPathOverride, TimeSpan timeout)
        {
            _agyPathOverride = agyPathOverride;
            Timeout = timeout > TimeSpan.Zero ? timeout : TimeSpan.FromSeconds(90);
        }

        public static string Locate(string overridePath)
        {
            if (!string.IsNullOrWhiteSpace(overridePath))
            {
                string expanded = Environment.ExpandEnvironmentVariables(overridePath.Trim());
                try
                {
                    if (File.Exists(expanded))
                        return Path.GetFullPath(expanded);
                }
                catch
                {
                    // Ignore invalid path and continue searching defaults.
                }
            }

            try
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrEmpty(localAppData))
                {
                    string candidate = Path.Combine(localAppData, "agy", "bin", "agy.exe");
                    if (File.Exists(candidate))
                        return candidate;
                }
            }
            catch
            {
                // Ignore environment access issues.
            }

            string pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(pathEnv))
            {
                string[] names = Path.DirectorySeparatorChar == '\\'
                    ? new[] { "agy.exe", "agy.cmd", "agy" }
                    : new[] { "agy", "agy.exe", "agy.cmd" };

                string[] dirs = pathEnv.Split(Path.PathSeparator);
                for (int i = 0; i < dirs.Length; i++)
                {
                    string dir = dirs[i];
                    if (string.IsNullOrWhiteSpace(dir))
                        continue;
                    dir = dir.Trim().Trim('"');
                    for (int j = 0; j < names.Length; j++)
                    {
                        try
                        {
                            string candidate = Path.Combine(dir, names[j]);
                            if (File.Exists(candidate))
                                return candidate;
                        }
                        catch
                        {
                            // Ignore inaccessible PATH entry.
                        }
                    }
                }
            }

            return null;
        }

        public Task<QuotaSnapshot> FetchAsync(CancellationToken ct)
        {
            return Task.Run(() => FetchInternalAsync(ct), ct);
        }

        private async Task<QuotaSnapshot> FetchInternalAsync(CancellationToken ct)
        {
            string overridePath = _agyPathOverride != null ? _agyPathOverride() : null;
            string cliPath = Locate(overridePath);
            if (string.IsNullOrEmpty(cliPath))
            {
                return MakeError(
                    QuotaStatus.CliNotInstalled,
                    "Instala Antigravity CLI (agy) e inicia sesión para ver la cuota",
                    "");
            }

            ConversationDbReader.CleanupStaleTempDirs(ConversationDbReader.TempBaseDir, ConversationDbReader.StaleTempMaxAge);

            string tempDir = Path.Combine(ConversationDbReader.TempBaseDir, "ag-usage-agy-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tempDir);
            }
            catch
            {
                tempDir = Path.GetTempPath();
            }

            Process process = null;
            bool stdoutOverflow = false;
            bool timedOut = false;

            try
            {
                var psi = CreateStartInfo(cliPath, tempDir);
                process = new Process { StartInfo = psi };
                if (!process.Start())
                    return MakeError(QuotaStatus.Error, "No se pudo iniciar agy.", cliPath);

                try
                {
                    process.StandardInput.Close();
                }
                catch
                {
                    // Process may have exited immediately.
                }

                var stdoutRead = ReadStreamLimitedAsync(process.StandardOutput.BaseStream, MaxStdoutBytes, () =>
                {
                    stdoutOverflow = true;
                    TryKillTree(process);
                });
                var stderrRead = ReadStreamLimitedAsync(process.StandardError.BaseStream, MaxStderrBytes, null);

                using (var timeoutCts = new CancellationTokenSource(Timeout))
                using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token))
                {
                    using (linkedCts.Token.Register(() => TryKillTree(process)))
                    {
                        try
                        {
                            await WaitForExitAsync(process, linkedCts.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            if (ct.IsCancellationRequested)
                            {
                                TryKillTree(process);
                                throw;
                            }
                            timedOut = true;
                            TryKillTree(process);
                        }
                    }
                }

                if (timedOut)
                {
                    return MakeError(
                        QuotaStatus.Timeout,
                        "La consulta de cuota tardó demasiado y fue cancelada.",
                        cliPath);
                }

                StreamReadResult stdoutRes;
                StreamReadResult stderrRes;
                try
                {
                    stdoutRes = await stdoutRead.ConfigureAwait(false);
                }
                catch
                {
                    stdoutRes = new StreamReadResult(new byte[0], stdoutOverflow);
                }
                try
                {
                    stderrRes = await stderrRead.ConfigureAwait(false);
                }
                catch
                {
                    stderrRes = new StreamReadResult(new byte[0], false);
                }

                if (stdoutOverflow || stdoutRes.Overflow)
                {
                    return MakeError(
                        QuotaStatus.Error,
                        "La respuesta de agy superó el límite de 1 MiB.",
                        cliPath);
                }

                string stdout = Encoding.UTF8.GetString(stdoutRes.Bytes);
                string stderr = Encoding.UTF8.GetString(stderrRes.Bytes);

                int exitCode;
                try
                {
                    exitCode = process.ExitCode;
                }
                catch
                {
                    exitCode = -1;
                }

                if (exitCode != 0)
                {
                    return ClassifyFailure(exitCode, stdout, stderr, cliPath);
                }

                QuotaSnapshot snapshot = QuotaParser.Parse(stdout);
                snapshot.CliPath = cliPath;
                snapshot.FetchedUtc = DateTime.UtcNow;

                if (snapshot.Status != QuotaStatus.Ok)
                {
                    string combined = (stderr + "\n" + stdout).ToLowerInvariant();
                    QuotaStatus? classified = ClassifyText(combined);
                    if (classified.HasValue && classified.Value != QuotaStatus.Error)
                    {
                        snapshot.Status = classified.Value;
                        snapshot.Error = DefaultMessageForStatus(classified.Value, stderr);
                    }
                }

                return snapshot;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return MakeError(
                    QuotaStatus.CliNotInstalled,
                    "No se pudo ejecutar Antigravity CLI (agy).",
                    cliPath);
            }
            catch
            {
                return MakeError(
                    QuotaStatus.Error,
                    "Error al consultar la cuota de agy.",
                    cliPath);
            }
            finally
            {
                if (process != null)
                {
                    try { process.Dispose(); } catch { }
                }
                TryDeleteDirectory(tempDir);
            }
        }

        private static ProcessStartInfo CreateStartInfo(string cliPath, string workingDir)
        {
            bool isBatch = cliPath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
                           cliPath.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

            string fileName;
            string arguments;
            if (isBatch)
            {
                fileName = Environment.GetEnvironmentVariable("COMSPEC");
                if (string.IsNullOrEmpty(fileName))
                    fileName = "cmd.exe";
                arguments = "/d /s /c \"\"" + cliPath + "\" usage --json\"";
            }
            else
            {
                fileName = cliPath;
                arguments = "usage --json";
            }

            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                WorkingDirectory = workingDir,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };

            psi.EnvironmentVariables["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
            return psi;
        }

        private sealed class StreamReadResult
        {
            public readonly byte[] Bytes;
            public readonly bool Overflow;

            public StreamReadResult(byte[] bytes, bool overflow)
            {
                Bytes = bytes;
                Overflow = overflow;
            }
        }

        private static Task<StreamReadResult> ReadStreamLimitedAsync(Stream stream, int maxBytes, Action onOverflow)
        {
            return Task.Run(() =>
            {
                using (var ms = new MemoryStream())
                {
                    byte[] buffer = new byte[8192];
                    bool overflow = false;
                    while (true)
                    {
                        int read;
                        try
                        {
                            read = stream.Read(buffer, 0, buffer.Length);
                        }
                        catch
                        {
                            break;
                        }

                        if (read <= 0)
                            break;

                        if (!overflow)
                        {
                            int remaining = maxBytes - (int)ms.Length;
                            if (read > remaining)
                            {
                                overflow = true;
                                if (onOverflow != null)
                                {
                                    onOverflow();
                                    break;
                                }
                                if (remaining > 0)
                                    ms.Write(buffer, 0, remaining);
                            }
                            else
                            {
                                ms.Write(buffer, 0, read);
                            }
                        }
                    }
                    return new StreamReadResult(ms.ToArray(), overflow);
                }
            });
        }

        private static Task WaitForExitAsync(Process process, CancellationToken ct)
        {
            if (process.HasExited)
                return Task.CompletedTask;

            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            EventHandler handler = (sender, args) => tcs.TrySetResult(true);
            process.EnableRaisingEvents = true;
            process.Exited += handler;

            if (process.HasExited)
            {
                process.Exited -= handler;
                return Task.CompletedTask;
            }

            var reg = ct.Register(() => tcs.TrySetCanceled());
            return tcs.Task.ContinueWith(t =>
            {
                process.Exited -= handler;
                reg.Dispose();
                if (t.IsCanceled)
                    throw new OperationCanceledException(ct);
            }, TaskScheduler.Default);
        }

        private static QuotaSnapshot ClassifyFailure(int exitCode, string stdout, string stderr, string cliPath)
        {
            string combined = (stderr + "\n" + stdout).ToLowerInvariant();
            QuotaStatus status = ClassifyText(combined) ?? QuotaStatus.Error;
            string message = DefaultMessageForStatus(status, stderr);
            if (status == QuotaStatus.Error && string.IsNullOrEmpty(SanitizeMessage(stderr)))
            {
                message = "agy devolvió código de salida " + exitCode + ".";
            }
            return MakeError(status, message, cliPath);
        }

        internal static QuotaStatus? ClassifyText(string lowerText)
        {
            if (string.IsNullOrEmpty(lowerText))
                return null;

            if (lowerText.IndexOf("unknown command", StringComparison.Ordinal) >= 0 ||
                lowerText.IndexOf("unknown subcommand", StringComparison.Ordinal) >= 0 ||
                (lowerText.IndexOf("usage", StringComparison.Ordinal) >= 0 &&
                 (lowerText.IndexOf("not recognized", StringComparison.Ordinal) >= 0 ||
                  lowerText.IndexOf("unrecognized", StringComparison.Ordinal) >= 0 ||
                  lowerText.IndexOf("no such command", StringComparison.Ordinal) >= 0 ||
                  lowerText.IndexOf("invalid command", StringComparison.Ordinal) >= 0)))
            {
                return QuotaStatus.CliTooOld;
            }

            if (lowerText.IndexOf("api key", StringComparison.Ordinal) >= 0 ||
                lowerText.IndexOf("api-key", StringComparison.Ordinal) >= 0 ||
                lowerText.IndexOf("gemini_api_key", StringComparison.Ordinal) >= 0)
            {
                return QuotaStatus.ApiKeyMode;
            }

            if (lowerText.IndexOf("sign in", StringComparison.Ordinal) >= 0 ||
                lowerText.IndexOf("not signed in", StringComparison.Ordinal) >= 0 ||
                lowerText.IndexOf("not logged in", StringComparison.Ordinal) >= 0 ||
                lowerText.IndexOf("login", StringComparison.Ordinal) >= 0 ||
                lowerText.IndexOf("log in", StringComparison.Ordinal) >= 0 ||
                lowerText.IndexOf("unauthenticated", StringComparison.Ordinal) >= 0 ||
                lowerText.IndexOf("authentication required", StringComparison.Ordinal) >= 0 ||
                lowerText.IndexOf("invalid_grant", StringComparison.Ordinal) >= 0 ||
                lowerText.IndexOf("expired or revoked", StringComparison.Ordinal) >= 0 ||
                lowerText.IndexOf("401", StringComparison.Ordinal) >= 0)
            {
                return QuotaStatus.NotSignedIn;
            }

            return null;
        }

        private static string DefaultMessageForStatus(QuotaStatus status, string stderr)
        {
            switch (status)
            {
                case QuotaStatus.CliNotInstalled:
                    return "Instala Antigravity CLI (agy) e inicia sesión para ver la cuota";
                case QuotaStatus.CliTooOld:
                    return "Actualiza Antigravity CLI (agy >= 1.5.22) para consultar la cuota.";
                case QuotaStatus.ApiKeyMode:
                    return "La cuota no está disponible en modo API key.";
                case QuotaStatus.NotSignedIn:
                    return "Inicia sesión en Antigravity CLI (agy) para ver la cuota.";
                case QuotaStatus.Timeout:
                    return "La consulta de cuota tardó demasiado y fue cancelada.";
                default:
                    string clean = SanitizeMessage(stderr);
                    return string.IsNullOrEmpty(clean) ? "Error al consultar la cuota de agy." : clean;
            }
        }

        internal static string SanitizeMessage(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "";

            var sb = new StringBuilder(Math.Min(raw.Length, MaxSanitizedErrorLen));
            bool lastWasSpace = true;
            for (int i = 0; i < raw.Length && sb.Length < MaxSanitizedErrorLen; i++)
            {
                char c = raw[i];
                if (c < 0x20 || c == 0x7F || char.IsWhiteSpace(c))
                {
                    if (!lastWasSpace)
                    {
                        sb.Append(' ');
                        lastWasSpace = true;
                    }
                }
                else
                {
                    sb.Append(c);
                    lastWasSpace = false;
                }
            }
            string result = sb.ToString().Trim();
            if (result.Length > MaxSanitizedErrorLen)
                result = result.Substring(0, MaxSanitizedErrorLen);
            return result;
        }

        private static void TryKillTree(Process process)
        {
            if (process == null)
                return;

            try
            {
                if (process.HasExited)
                    return;
            }
            catch
            {
                return;
            }

#if NET8_0_OR_GREATER
            try
            {
                process.Kill(true);
                return;
            }
            catch
            {
                // Fall back below.
            }
#else
            try
            {
                int pid = process.Id;
                var tk = new ProcessStartInfo
                {
                    FileName = "taskkill",
                    Arguments = "/T /F /PID " + pid,
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using (var p = Process.Start(tk))
                {
                    if (p != null)
                        p.WaitForExit(3000);
                }
            }
            catch
            {
                // Fall back to direct kill below.
            }
#endif
            try
            {
                if (!process.HasExited)
                    process.Kill();
            }
            catch
            {
                // Process already exited.
            }
        }

        private static void TryDeleteDirectory(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
                    return;

                string fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string fullTempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string fullTempBase = Path.GetFullPath(ConversationDbReader.TempBaseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                if (string.Equals(fullPath, fullTempRoot, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(fullPath, fullTempBase, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
                    return;

                Directory.Delete(fullPath, true);
            }
            catch
            {
                // Best effort cleanup.
            }
        }

        private static QuotaSnapshot MakeError(QuotaStatus status, string error, string cliPath)
        {
            return new QuotaSnapshot
            {
                Status = status,
                Error = error,
                CliPath = cliPath ?? "",
                FetchedUtc = DateTime.UtcNow,
            };
        }
    }
}
