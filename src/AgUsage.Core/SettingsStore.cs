using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace AgUsage.Core
{
    public static class SettingsStore
    {
        public static string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AGUsageOverlay");

        public static AppSettings Load()
        {
            var defaults = new AppSettings();
            try
            {
                string path = Path.Combine(Dir, "settings.json");
                if (!File.Exists(path))
                    return defaults;

                string text = File.ReadAllText(path, Encoding.UTF8);
                var dict = Json.Parse(text) as Dictionary<string, object>;
                if (dict == null)
                    return defaults;

                var s = new AppSettings();
                s.QuotaRefreshSeconds = ClampInt(ReadInt(dict, "QuotaRefreshSeconds", defaults.QuotaRefreshSeconds), 15, 3600);
                s.RealtimePollSeconds = ClampInt(ReadInt(dict, "RealtimePollSeconds", defaults.RealtimePollSeconds), 1, 30);
                s.WeekMode = ReadEnum(dict, "WeekMode", defaults.WeekMode);
                s.Hotkey = ReadEnum(dict, "Hotkey", defaults.Hotkey);
                s.SwallowHotkey = ReadBool(dict, "SwallowHotkey", defaults.SwallowHotkey);
                s.OverlayX = ReadInt(dict, "OverlayX", defaults.OverlayX);
                s.OverlayY = ReadInt(dict, "OverlayY", defaults.OverlayY);
                s.HasSavedPosition = dict.ContainsKey("HasSavedPosition")
                    ? ReadBool(dict, "HasSavedPosition", false)
                    : (s.OverlayX >= 0 && s.OverlayY >= 0);
                int rawWidth = ReadInt(dict, "OverlayWidth", defaults.OverlayWidth);
                s.OverlayWidth = rawWidth <= 0 ? 0 : ClampInt(rawWidth, 260, 680);
                s.OpacityPercent = ClampInt(ReadInt(dict, "OpacityPercent", defaults.OpacityPercent), 40, 100);
                s.ScalePercent = ClampInt(ReadInt(dict, "ScalePercent", defaults.ScalePercent), 75, 180);
                s.UiScale = AppSettings.ClampUiScale(ReadFloat(dict, "UiScale", defaults.UiScale));
                // Read legacy ClickThrough for backward compatibility, but always start interactive.
                ReadBool(dict, "ClickThrough", defaults.ClickThrough);
                s.ClickThrough = false;
                s.SnapToEdge = ReadBool(dict, "SnapToEdge", defaults.SnapToEdge);
                s.HoverToPeek = ReadBool(dict, "HoverToPeek", defaults.HoverToPeek);
                s.Minimized = ReadBool(dict, "Minimized", defaults.Minimized);
                s.ShowProjectActivity = ReadBool(dict, "ShowProjectActivity", defaults.ShowProjectActivity);
                s.ShowOnStartup = ReadBool(dict, "ShowOnStartup", defaults.ShowOnStartup);
                s.StartWithWindows = ReadBool(dict, "StartWithWindows", defaults.StartWithWindows);
                s.AutoCheckUpdates = ReadBool(dict, "AutoCheckUpdates", defaults.AutoCheckUpdates);
                s.UpdateFeedUrl = ReadString(dict, "UpdateFeedUrl", defaults.UpdateFeedUrl) ?? "";
                s.AgyPath = ReadString(dict, "AgyPath", defaults.AgyPath) ?? "";
                s.ShowTokenBreakdown = ReadBool(dict, "ShowTokenBreakdown", defaults.ShowTokenBreakdown);
                s.Compact = ReadBool(dict, "Compact", defaults.Compact);
                s.DismissedCompletedProjects = ReadDismissedProjects(dict, DateTime.UtcNow);
                s.DismissedOverlayUpdateVersion = UpdateBannerPolicy.NormalizeVersion(ReadString(dict, "DismissedOverlayUpdateVersion", defaults.DismissedOverlayUpdateVersion));
                s.DismissedAgyUpdateVersion = UpdateBannerPolicy.NormalizeVersion(ReadString(dict, "DismissedAgyUpdateVersion", defaults.DismissedAgyUpdateVersion));

                object rootsObj;
                if (dict.TryGetValue("ExtraHistoryRoots", out rootsObj) && rootsObj is List<object>)
                {
                    var list = (List<object>)rootsObj;
                    s.ExtraHistoryRoots = new List<string>();
                    for (int i = 0; i < list.Count; i++)
                    {
                        var rs = list[i] as string;
                        if (!string.IsNullOrWhiteSpace(rs))
                            s.ExtraHistoryRoots.Add(rs.Trim());
                    }
                }
                else
                {
                    s.ExtraHistoryRoots = new List<string>();
                }

                return s;
            }
            catch
            {
                return defaults;
            }
        }

        public static void Save(AppSettings s)
        {
            if (s == null)
                return;

            try
            {
                Directory.CreateDirectory(Dir);
                int clampedWidth = s.OverlayWidth <= 0 ? 0 : ClampInt(s.OverlayWidth, 260, 680);
                var prunedDismissed = ProjectDismissalFilter.Prune(s.DismissedCompletedProjects, DateTime.UtcNow);
                var dismissedJson = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in prunedDismissed)
                {
                    dismissedJson[kv.Key] = new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        { "DismissedAtUtc", kv.Value.DismissedAtUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) },
                        { "LastActivityUtc", kv.Value.LastActivityUtc == default(DateTime) ? "" : kv.Value.LastActivityUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) },
                        { "CompletedSteps", kv.Value.CompletedSteps },
                        { "TotalSteps", kv.Value.TotalSteps },
                        { "StepCount", kv.Value.StepCount },
                    };
                }

                var dict = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "QuotaRefreshSeconds", ClampInt(s.QuotaRefreshSeconds, 15, 3600) },
                    { "RealtimePollSeconds", ClampInt(s.RealtimePollSeconds, 1, 30) },
                    { "WeekMode", (int)s.WeekMode },
                    { "Hotkey", (int)s.Hotkey },
                    { "SwallowHotkey", s.SwallowHotkey },
                    { "OverlayX", s.OverlayX },
                    { "OverlayY", s.OverlayY },
                    { "HasSavedPosition", s.HasSavedPosition },
                    { "OverlayWidth", clampedWidth },
                    { "OpacityPercent", ClampInt(s.OpacityPercent, 40, 100) },
                    { "ScalePercent", ClampInt(s.ScalePercent, 75, 180) },
                    { "UiScale", AppSettings.ClampUiScale(s.UiScale) },
                    // Never persist ClickThrough=true so an abrupt shutdown cannot trap the next startup.
                    { "ClickThrough", false },
                    { "SnapToEdge", s.SnapToEdge },
                    { "HoverToPeek", s.HoverToPeek },
                    { "Minimized", s.Minimized },
                    { "ShowProjectActivity", s.ShowProjectActivity },
                    { "ShowOnStartup", s.ShowOnStartup },
                    { "StartWithWindows", s.StartWithWindows },
                    { "AutoCheckUpdates", s.AutoCheckUpdates },
                    { "UpdateFeedUrl", s.UpdateFeedUrl ?? "" },
                    { "AgyPath", s.AgyPath ?? "" },
                    { "ExtraHistoryRoots", s.ExtraHistoryRoots ?? new List<string>() },
                    { "ShowTokenBreakdown", s.ShowTokenBreakdown },
                    { "Compact", s.Compact },
                    { "DismissedCompletedProjects", dismissedJson },
                    { "DismissedOverlayUpdateVersion", UpdateBannerPolicy.NormalizeVersion(s.DismissedOverlayUpdateVersion) },
                    { "DismissedAgyUpdateVersion", UpdateBannerPolicy.NormalizeVersion(s.DismissedAgyUpdateVersion) },
                };

                string json = Json.Serialize(dict);
                string targetPath = Path.Combine(Dir, "settings.json");
                string tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";

                using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var sw = new StreamWriter(fs, new UTF8Encoding(false)))
                {
                    sw.Write(json);
                    sw.Flush();
                    fs.Flush(true);
                }

                try
                {
                    if (File.Exists(targetPath))
                        File.Replace(tempPath, targetPath, null);
                    else
                        File.Move(tempPath, targetPath);
                }
                catch
                {
                    if (File.Exists(targetPath))
                        File.Delete(targetPath);
                    File.Move(tempPath, targetPath);
                }
            }
            catch
            {
                // Never throw from SettingsStore.Save.
            }
        }

        private static int ClampInt(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static int ReadInt(Dictionary<string, object> dict, string key, int fallback)
        {
            object val;
            if (!dict.TryGetValue(key, out val) || val == null)
                return fallback;
            if (val is double)
            {
                double d = (double)val;
                if (double.IsNaN(d) || double.IsInfinity(d) || d < int.MinValue || d > int.MaxValue)
                    return fallback;
                return (int)Math.Round(d);
            }
            return fallback;
        }

        private static float ReadFloat(Dictionary<string, object> dict, string key, float fallback)
        {
            object val;
            if (!dict.TryGetValue(key, out val) || val == null)
                return fallback;
            if (val is double)
            {
                double d = (double)val;
                if (double.IsNaN(d) || double.IsInfinity(d))
                    return fallback;
                return (float)d;
            }
            return fallback;
        }

        private static bool ReadBool(Dictionary<string, object> dict, string key, bool fallback)
        {
            object val;
            if (!dict.TryGetValue(key, out val) || val == null)
                return fallback;
            if (val is bool)
                return (bool)val;
            return fallback;
        }

        private static string ReadString(Dictionary<string, object> dict, string key, string fallback)
        {
            object val;
            if (!dict.TryGetValue(key, out val) || val == null)
                return fallback;
            var s = val as string;
            return s != null ? s : fallback;
        }

        private static T ReadEnum<T>(Dictionary<string, object> dict, string key, T fallback) where T : struct
        {
            object val;
            if (!dict.TryGetValue(key, out val) || val == null)
                return fallback;

            if (val is double)
            {
                int iv = (int)Math.Round((double)val);
                if (Enum.IsDefined(typeof(T), iv))
                    return (T)Enum.ToObject(typeof(T), iv);
            }
            else if (val is string)
            {
                T parsed;
                if (Enum.TryParse((string)val, true, out parsed) && Enum.IsDefined(typeof(T), parsed))
                    return parsed;
            }
            return fallback;
        }

        private static Dictionary<string, DismissedProjectEntry> ReadDismissedProjects(Dictionary<string, object> dict, DateTime nowUtc)
        {
            var raw = new Dictionary<string, DismissedProjectEntry>(StringComparer.OrdinalIgnoreCase);
            object obj;
            if (!dict.TryGetValue("DismissedCompletedProjects", out obj) || !(obj is Dictionary<string, object>))
                return raw;

            var entries = (Dictionary<string, object>)obj;
            foreach (var kv in entries)
            {
                if (string.IsNullOrWhiteSpace(kv.Key))
                    continue;
                var ed = kv.Value as Dictionary<string, object>;
                if (ed == null)
                    continue;

                DateTime dismissedAt = ReadUtcDateTime(ed, "DismissedAtUtc");
                if (dismissedAt == default(DateTime))
                    continue;

                raw[kv.Key.Trim()] = new DismissedProjectEntry
                {
                    DismissedAtUtc = dismissedAt,
                    LastActivityUtc = ReadUtcDateTime(ed, "LastActivityUtc"),
                    CompletedSteps = Math.Max(0, ReadInt(ed, "CompletedSteps", 0)),
                    TotalSteps = Math.Max(0, ReadInt(ed, "TotalSteps", 0)),
                    StepCount = Math.Max(0, ReadInt(ed, "StepCount", 0)),
                };
            }

            return ProjectDismissalFilter.Prune(raw, nowUtc);
        }

        private static DateTime ReadUtcDateTime(Dictionary<string, object> dict, string key)
        {
            string s = ReadString(dict, key, null);
            if (string.IsNullOrWhiteSpace(s))
                return default(DateTime);
            DateTime dt;
            if (DateTime.TryParse(s.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out dt))
            {
                return dt.Kind == DateTimeKind.Utc ? dt : dt.ToUniversalTime();
            }
            return default(DateTime);
        }
    }
}
