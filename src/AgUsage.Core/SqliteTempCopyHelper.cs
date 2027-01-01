using System;
using System.IO;

namespace AgUsage.Core
{
    /// <summary>
    /// Safe bounded temporary copy and cleanup helpers for read-only SQLite access.
    /// Rejects reparse points, enforces cumulative byte limits across main/-wal/-shm,
    /// and restricts temporary directories to known prefixes under TempBaseDir.
    /// </summary>
    internal static class SqliteTempCopyHelper
    {
        internal static readonly string TempBaseDir = Path.Combine(Path.GetTempPath(), "AGUsageOverlay");
        internal const long MaxSqliteCopyBytes = 128L * 1024 * 1024;
        internal static readonly TimeSpan StaleTempMaxAge = TimeSpan.FromMinutes(2);
        internal static readonly string[] AllowedTempPrefixes = new[] { "ag-usage-db-", "ag-usage-agy-", "ag-act-" };

        private const int CopyBufferSize = 81920;

        internal static bool IsReparsePoint(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;

            try
            {
                FileAttributes attrs = File.GetAttributes(path);
                return attrs != (FileAttributes)(-1) && (attrs & FileAttributes.ReparsePoint) != 0;
            }
            catch
            {
                return false;
            }
        }

        internal static bool EnsureSafeTempBaseDir(string baseDir)
        {
            if (string.IsNullOrEmpty(baseDir))
                return false;

            try
            {
                string fullBase = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (string.IsNullOrEmpty(fullBase))
                    return false;

                if (IsReparsePoint(fullBase))
                    return false;

                if (File.Exists(fullBase))
                    return false;

                if (!Directory.Exists(fullBase))
                    Directory.CreateDirectory(fullBase);

                return Directory.Exists(fullBase) && !IsReparsePoint(fullBase);
            }
            catch
            {
                return false;
            }
        }

        internal static bool TryCheckTotalCopySize(string sourcePath, long maxBytes, out long totalBytes)
        {
            totalBytes = 0;
            if (string.IsNullOrEmpty(sourcePath) || maxBytes < 0)
                return false;

            string[] candidates = new[] { sourcePath, sourcePath + "-wal", sourcePath + "-shm" };
            for (int i = 0; i < candidates.Length; i++)
            {
                string path = candidates[i];
                long len;
                try
                {
                    if (IsReparsePoint(path))
                        return false;

                    if (!File.Exists(path))
                        continue;

                    var info = new FileInfo(path);
                    FileAttributes attrs = info.Attributes;
                    if (attrs != (FileAttributes)(-1) && (attrs & FileAttributes.ReparsePoint) != 0)
                        return false;

                    len = info.Length;
                }
                catch (FileNotFoundException)
                {
                    continue;
                }
                catch (DirectoryNotFoundException)
                {
                    continue;
                }
                catch
                {
                    return false;
                }

                if (len < 0 || len > maxBytes - totalBytes)
                    return false;

                totalBytes += len;
            }
            return true;
        }

        internal static bool TryCopyFileShared(string src, string dst, ref long remainingBytes)
        {
            if (string.IsNullOrEmpty(src) || string.IsNullOrEmpty(dst) || remainingBytes < 0)
                return false;

            if (IsReparsePoint(src) || IsReparsePoint(dst))
                return false;

            try
            {
                byte[] buffer = new byte[CopyBufferSize];
                using (var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var output = new FileStream(dst, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    while (true)
                    {
                        int read = input.Read(buffer, 0, buffer.Length);
                        if (read <= 0)
                            break;
                        if (read > remainingBytes)
                            return false;
                        output.Write(buffer, 0, read);
                        remainingBytes -= read;
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static bool TryCopySqliteSet(
            string sourcePath,
            string prefix,
            out string tempDir,
            out string copiedDbPath,
            long maxBytes = MaxSqliteCopyBytes)
        {
            tempDir = null;
            copiedDbPath = null;

            if (string.IsNullOrEmpty(sourcePath) || !IsAllowedPrefix(prefix) || maxBytes < 0)
                return false;

            string fileName;
            try
            {
                fileName = Path.GetFileName(sourcePath);
            }
            catch
            {
                return false;
            }

            if (string.IsNullOrEmpty(fileName) || fileName == "." || fileName == "..")
                return false;

            CleanupStaleTempDirs(TempBaseDir, StaleTempMaxAge);

            long totalBytes;
            if (!TryCheckTotalCopySize(sourcePath, maxBytes, out totalBytes))
                return false;

            if (!File.Exists(sourcePath))
                return false;

            if (!EnsureSafeTempBaseDir(TempBaseDir))
                return false;

            string candidateDir;
            try
            {
                candidateDir = Path.Combine(TempBaseDir, prefix + Guid.NewGuid().ToString("N"));
                if (Directory.Exists(candidateDir) || File.Exists(candidateDir) || IsReparsePoint(candidateDir))
                    return false;

                Directory.CreateDirectory(candidateDir);
                if (IsReparsePoint(candidateDir))
                    return false;
            }
            catch
            {
                return false;
            }

            bool ok = false;
            try
            {
                long remaining = maxBytes;
                string copyPath = Path.Combine(candidateDir, fileName);
                if (!TryCopyFileShared(sourcePath, copyPath, ref remaining))
                    return false;

                string walSrc = sourcePath + "-wal";
                if (IsReparsePoint(walSrc))
                    return false;
                if (File.Exists(walSrc) && !TryCopyFileShared(walSrc, copyPath + "-wal", ref remaining))
                    return false;

                string shmSrc = sourcePath + "-shm";
                if (IsReparsePoint(shmSrc))
                    return false;
                if (File.Exists(shmSrc) && !TryCopyFileShared(shmSrc, copyPath + "-shm", ref remaining))
                    return false;

                tempDir = candidateDir;
                copiedDbPath = copyPath;
                ok = true;
                return true;
            }
            finally
            {
                if (!ok)
                    CleanupTempDir(candidateDir);
            }
        }

        internal static void CleanupTempDir(string tempDir)
        {
            if (string.IsNullOrEmpty(tempDir))
                return;

            try
            {
                string fullTarget = Path.GetFullPath(tempDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (string.IsNullOrEmpty(fullTarget) || !Directory.Exists(fullTarget))
                    return;

                string name = Path.GetFileName(fullTarget);
                if (!HasAllowedTempPrefix(name))
                    return;

                string parent = Path.GetDirectoryName(fullTarget);
                if (string.IsNullOrEmpty(parent))
                    return;
                parent = parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                string fullBase = Path.GetFullPath(TempBaseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string fullTemp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                StringComparison comparison = GetPathComparison();

                bool underBase = string.Equals(parent, fullBase, comparison)
                    && fullTarget.StartsWith(fullBase + Path.DirectorySeparatorChar, comparison)
                    && !IsReparsePoint(fullBase);
                bool underTemp = string.Equals(parent, fullTemp, comparison)
                    && fullTarget.StartsWith(fullTemp + Path.DirectorySeparatorChar, comparison)
                    && !IsReparsePoint(fullTemp);

                if (!underBase && !underTemp)
                    return;

                if (IsReparsePoint(fullTarget))
                    return;

                Directory.Delete(fullTarget, true);
            }
            catch
            {
                // Best effort cleanup.
            }
        }

        internal static void CleanupStaleTempDirs(string baseDir, TimeSpan maxAge)
        {
            try
            {
                if (string.IsNullOrEmpty(baseDir))
                    return;

                string fullBase = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!Directory.Exists(fullBase))
                    return;

                if (IsReparsePoint(fullBase))
                    return;

                if (maxAge < TimeSpan.Zero)
                    maxAge = TimeSpan.Zero;

                DateTime cutoffUtc = DateTime.UtcNow - maxAge;
                string basePrefix = fullBase + Path.DirectorySeparatorChar;
                StringComparison comparison = GetPathComparison();

                string[] subDirs = Directory.GetDirectories(fullBase);
                for (int i = 0; i < subDirs.Length; i++)
                {
                    try
                    {
                        string sub = subDirs[i];
                        string name = Path.GetFileName(sub);
                        if (!HasAllowedTempPrefix(name))
                            continue;

                        string fullSub = Path.GetFullPath(sub);
                        if (!fullSub.StartsWith(basePrefix, comparison))
                            continue;

                        if (IsReparsePoint(fullSub))
                            continue;

                        if (Directory.GetLastWriteTimeUtc(fullSub) > cutoffUtc)
                            continue;

                        Directory.Delete(fullSub, true);
                    }
                    catch
                    {
                        // Best effort cleanup per directory.
                    }
                }
            }
            catch
            {
                // Best effort cleanup.
            }
        }

        private static bool IsAllowedPrefix(string prefix)
        {
            if (string.IsNullOrEmpty(prefix))
                return false;

            for (int i = 0; i < AllowedTempPrefixes.Length; i++)
            {
                if (string.Equals(prefix, AllowedTempPrefixes[i], StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        private static bool HasAllowedTempPrefix(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;

            for (int i = 0; i < AllowedTempPrefixes.Length; i++)
            {
                if (name.StartsWith(AllowedTempPrefixes[i], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static StringComparison GetPathComparison()
        {
            return Path.DirectorySeparatorChar == '\\'
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
        }
    }
}
