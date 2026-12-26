using System;
using System.Collections.Generic;
using System.IO;

namespace AgUsage.Core
{
    public sealed class HistoryDb
    {
        public string Path;
        public string Client;
        public string SessionId;
    }

    public static class HistoryLocator
    {
        public static List<HistoryDb> FindDatabases(IEnumerable<string> extraRoots)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return FindDatabases(home, extraRoots);
        }

        public static List<HistoryDb> FindDatabases(string homeDir, IEnumerable<string> extraRoots)
        {
            var result = new List<HistoryDb>();
            var comparer = Path.DirectorySeparatorChar == '\\'
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;
            var seenPaths = new HashSet<string>(comparer);

            var roots = EnumerateRoots(homeDir, extraRoots);
            for (int i = 0; i < roots.Count; i++)
            {
                string root = roots[i].Dir;
                string client = roots[i].Client;
                if (string.IsNullOrWhiteSpace(root))
                    continue;

                string scanDir = ResolveScanDir(root);
                if (scanDir == null)
                    continue;

                string[] files;
                try
                {
                    files = Directory.GetFiles(scanDir, "*.db", SearchOption.TopDirectoryOnly);
                }
                catch
                {
                    continue;
                }

                for (int j = 0; j < files.Length; j++)
                {
                    string file = files[j];
                    string fullPath;
                    try
                    {
                        fullPath = Path.GetFullPath(file);
                    }
                    catch
                    {
                        fullPath = file;
                    }

                    if (!seenPaths.Add(fullPath))
                        continue;

                    result.Add(new HistoryDb
                    {
                        Path = fullPath,
                        Client = client,
                        SessionId = Path.GetFileNameWithoutExtension(fullPath) ?? "",
                    });
                }
            }

            return result;
        }

        internal static List<string> GetWatchDirectories(string homeDir, IEnumerable<string> extraRoots)
        {
            var comparer = Path.DirectorySeparatorChar == '\\'
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;
            var seen = new HashSet<string>(comparer);
            var dirs = new List<string>();

            var roots = EnumerateRoots(homeDir, extraRoots);
            for (int i = 0; i < roots.Count; i++)
            {
                string scanDir = ResolveScanDir(roots[i].Dir);
                if (scanDir != null && seen.Add(scanDir))
                    dirs.Add(scanDir);
            }

            return dirs;
        }

        internal static string GetParentGeminiDir(string homeDir)
        {
            if (string.IsNullOrWhiteSpace(homeDir))
                return null;
            string dir = Path.Combine(homeDir, ".gemini");
            return Directory.Exists(dir) ? dir : null;
        }

        private struct RootEntry
        {
            public string Dir;
            public string Client;
        }

        private static List<RootEntry> EnumerateRoots(string homeDir, IEnumerable<string> extraRoots)
        {
            var roots = new List<RootEntry>();

            if (!string.IsNullOrWhiteSpace(homeDir))
            {
                string gemini = Path.Combine(homeDir, ".gemini");
                roots.Add(new RootEntry { Dir = Path.Combine(gemini, "antigravity"), Client = "App" });
                roots.Add(new RootEntry { Dir = Path.Combine(gemini, "antigravity-cli"), Client = "CLI" });
                roots.Add(new RootEntry { Dir = Path.Combine(gemini, "antigravity-ide"), Client = "IDE" });
                roots.Add(new RootEntry { Dir = Path.Combine(gemini, "antigravity-backup"), Client = "Otro" });
                roots.Add(new RootEntry { Dir = Path.Combine(gemini, "antigravity-acp"), Client = "ACP" });
                roots.Add(new RootEntry { Dir = Path.Combine(homeDir, ".config", "antigravity"), Client = "Otro" });

                string sessionsDir = Path.Combine(gemini, "sessions");
                if (Directory.Exists(sessionsDir))
                {
                    try
                    {
                        string[] subdirs = Directory.GetDirectories(sessionsDir);
                        for (int i = 0; i < subdirs.Length; i++)
                            roots.Add(new RootEntry { Dir = subdirs[i], Client = "Otro" });
                    }
                    catch
                    {
                        // Ignore inaccessible sessions directory.
                    }
                }
            }

            if (extraRoots != null)
            {
                foreach (var raw in extraRoots)
                {
                    if (string.IsNullOrWhiteSpace(raw))
                        continue;
                    string expanded = Environment.ExpandEnvironmentVariables(raw.Trim());
                    roots.Add(new RootEntry { Dir = expanded, Client = InferClient(expanded) });
                }
            }

            return roots;
        }

        private static string ResolveScanDir(string root)
        {
            try
            {
                if (!Directory.Exists(root))
                    return null;
                string conversations = Path.Combine(root, "conversations");
                if (Directory.Exists(conversations))
                    return conversations;
                return root;
            }
            catch
            {
                return null;
            }
        }

        private static string InferClient(string path)
        {
            string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string name = Path.GetFileName(trimmed) ?? "";
            if (name.Equals("conversations", StringComparison.OrdinalIgnoreCase))
            {
                string parent = Path.GetDirectoryName(trimmed);
                if (!string.IsNullOrEmpty(parent))
                    name = Path.GetFileName(parent) ?? "";
            }

            switch (name.ToLowerInvariant())
            {
                case "antigravity": return "App";
                case "antigravity-cli": return "CLI";
                case "antigravity-ide": return "IDE";
                case "antigravity-acp": return "ACP";
                default: return "Otro";
            }
        }
    }
}
