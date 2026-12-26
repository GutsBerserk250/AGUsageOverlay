using System;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AgUsage.Overlay
{
    internal static class AutoStart
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "AGUsageOverlay";

        public static string BuildCommandLine()
        {
            string exe = Application.ExecutablePath;
            return "\"" + exe + "\" --tray";
        }

        public static bool IsEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null) return false;
                    var val = key.GetValue(ValueName) as string;
                    return !string.IsNullOrWhiteSpace(val);
                }
            }
            catch
            {
                return false;
            }
        }

        public static void Sync(bool enable)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key == null) return;
                    if (enable)
                    {
                        string expected = BuildCommandLine();
                        string current = key.GetValue(ValueName) as string;
                        if (!string.Equals(current, expected, StringComparison.OrdinalIgnoreCase))
                        {
                            key.SetValue(ValueName, expected, RegistryValueKind.String);
                        }
                    }
                    else
                    {
                        if (key.GetValue(ValueName) != null)
                        {
                            key.DeleteValue(ValueName, false);
                        }
                    }
                }
            }
            catch
            {
                // Non-fatal (e.g. restricted registry policies or Wine quirks)
            }
        }
    }
}
