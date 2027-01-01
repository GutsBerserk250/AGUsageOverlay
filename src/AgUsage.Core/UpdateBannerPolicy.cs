using System;
using System.Text.RegularExpressions;

namespace AgUsage.Core
{
    public enum UpdateBannerKind
    {
        None = 0,
        Overlay = 1,
        Agy = 2,
    }

    public sealed class UpdateBannerDecision
    {
        public static readonly UpdateBannerDecision None = new UpdateBannerDecision
        {
            Kind = UpdateBannerKind.None,
            Version = "",
            Text = "",
        };

        public UpdateBannerKind Kind { get; set; } = UpdateBannerKind.None;
        public string Version { get; set; } = "";
        public string Text { get; set; } = "";
        public bool ShouldShow => Kind != UpdateBannerKind.None;
    }

    /// <summary>
    /// Evaluates whether the update banner should be displayed:
    /// actionable version comparison, Overlay priority over Agy,
    /// and per-version dismissal matching (net48 + net8.0).
    /// </summary>
    public static class UpdateBannerPolicy
    {
        public const int MaxVersionLength = 32;

        private static readonly Regex StrictSemVerRegex = new Regex(
            @"^\d+\.\d+(?:\.\d+)?(?:[-+][0-9A-Za-z\.\-]+)?$",
            RegexOptions.Compiled);

        public static string NormalizeVersion(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "";

            string s = raw.Trim();
            if (s.Length > 0 && (s[0] == 'v' || s[0] == 'V') &&
                (s.Length == 1 || char.IsDigit(s[1]) || char.IsWhiteSpace(s[1])))
            {
                s = s.Substring(1).Trim();
            }

            if (s.Length > MaxVersionLength)
                s = s.Substring(0, MaxVersionLength).Trim();

            return s;
        }

        public static UpdateBannerDecision Evaluate(
            UpdateInfo info,
            string currentOverlayVersion,
            string dismissedOverlayVersion,
            string dismissedAgyVersion)
        {
            if (info == null)
                return UpdateBannerDecision.None;

            string latestOverlay = NormalizeVersion(info.LatestOverlayVersion);
            string currentOverlay = NormalizeVersion(currentOverlayVersion);
            string dismissedOverlay = NormalizeVersion(dismissedOverlayVersion);
            if (IsParseableVersion(latestOverlay) &&
                IsParseableVersion(currentOverlay) &&
                UpdateManager.CompareVersions(latestOverlay, currentOverlay) > 0 &&
                !string.Equals(latestOverlay, dismissedOverlay, StringComparison.OrdinalIgnoreCase))
            {
                return new UpdateBannerDecision
                {
                    Kind = UpdateBannerKind.Overlay,
                    Version = latestOverlay,
                    Text = "↑ Nueva versión v" + latestOverlay + " disponible · clic para actualizar",
                };
            }

            string localAgy = NormalizeVersion(info.LocalAgyVersion);
            string latestAgy = NormalizeVersion(info.LatestAgyVersion);
            string dismissedAgy = NormalizeVersion(dismissedAgyVersion);
            if (IsParseableVersion(localAgy) &&
                IsParseableVersion(latestAgy) &&
                UpdateManager.CompareVersions(latestAgy, localAgy) > 0 &&
                !string.Equals(latestAgy, dismissedAgy, StringComparison.OrdinalIgnoreCase))
            {
                return new UpdateBannerDecision
                {
                    Kind = UpdateBannerKind.Agy,
                    Version = latestAgy,
                    Text = "↑ Antigravity CLI v" + latestAgy + " disponible (tienes v" + localAgy + ")",
                };
            }

            return UpdateBannerDecision.None;
        }

        private static bool IsParseableVersion(string normalizedVersion)
        {
            return !string.IsNullOrEmpty(normalizedVersion) &&
                   StrictSemVerRegex.IsMatch(normalizedVersion);
        }
    }
}
