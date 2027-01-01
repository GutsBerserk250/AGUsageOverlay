using System;

namespace AgUsage.Core
{
    /// <summary>
    /// Pure Win32 extended-style mask helpers, startup-safe click-through state,
    /// and NotifyIcon text formatting (net48 + net8.0).
    /// </summary>
    public static class ClickThroughPolicy
    {
        public const long WsExLayered = 0x00080000L;
        public const long WsExToolWindow = 0x00000080L;
        public const long WsExTopMost = 0x00000008L;
        public const long WsExNoActivate = 0x08000000L;
        public const long WsExTransparent = 0x00000020L;

        public const int MaxNotifyIconTextLength = 63;
        public const string ToggleHotkeyLabel = "Ctrl+Alt+T";

        private const string BadgeText = "Click-through";
        private const string BadgeSuffix = " · " + BadgeText;
        private const string DefaultBaseText = "AG Usage Overlay";

        public static string FormatMenuItemText(bool hotkeyRegistered)
        {
            return hotkeyRegistered
                ? "Modo Click-through (" + ToggleHotkeyLabel + ")"
                : "Modo Click-through (bandeja)";
        }

        public static long ApplyTransparentExStyle(long currentExStyle, bool clickThrough)
        {
            return clickThrough
                ? (currentExStyle | WsExTransparent)
                : (currentExStyle & ~WsExTransparent);
        }

        public static string FormatNotifyIconText(string baseText, bool clickThrough)
        {
            string normalized = string.IsNullOrWhiteSpace(baseText)
                ? DefaultBaseText
                : baseText.Trim();

            if (!clickThrough)
                return TruncateSafe(normalized, MaxNotifyIconTextLength);

            if (normalized.IndexOf(BadgeText, StringComparison.OrdinalIgnoreCase) >= 0
                && normalized.Length <= MaxNotifyIconTextLength)
            {
                return normalized;
            }

            int maxBaseLen = MaxNotifyIconTextLength - BadgeSuffix.Length;
            string trimmedBase = normalized.Length > maxBaseLen
                ? TruncateSafe(normalized, maxBaseLen).TrimEnd(' ', '·', '-', ':')
                : normalized;

            if (string.IsNullOrEmpty(trimmedBase))
                return BadgeText;

            string combined = trimmedBase + BadgeSuffix;
            return combined.Length <= MaxNotifyIconTextLength
                ? combined
                : TruncateSafe(combined, MaxNotifyIconTextLength);
        }

        private static string TruncateSafe(string text, int maxLength)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= maxLength)
                return text ?? "";
            if (maxLength <= 0)
                return "";

            int len = maxLength;
            if (char.IsHighSurrogate(text[len - 1]))
                len--;
            return text.Substring(0, len);
        }
    }

    /// <summary>
    /// Tracks effective runtime click-through state. Always initializes disabled
    /// so an abrupt shutdown can never trap the overlay behind click-through.
    /// </summary>
    public sealed class ClickThroughState
    {
        public bool IsEnabled { get; private set; }

        public ClickThroughState()
        {
            IsEnabled = false;
        }

        public bool ResetOnStartup()
        {
            return Set(false);
        }

        public bool Enable()
        {
            return Set(true);
        }

        public bool Disable()
        {
            return Set(false);
        }

        public bool Toggle()
        {
            IsEnabled = !IsEnabled;
            return IsEnabled;
        }

        public bool Set(bool enabled)
        {
            if (IsEnabled == enabled)
                return false;
            IsEnabled = enabled;
            return true;
        }
    }
}
