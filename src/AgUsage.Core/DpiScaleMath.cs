using System;

namespace AgUsage.Core
{
    /// <summary>
    /// Pure DPI and UI scaling helpers shared by AgUsage.Overlay and unit tests (net48 + net8.0).
    /// </summary>
    public static class DpiScaleMath
    {
        public const float MinDpiScale = 0.75f;
        public const float MaxDpiScale = 4.0f;
        public const float DefaultDpiScale = 1.0f;

        public static float ClampDpiScale(float dpiScale)
        {
            if (float.IsNaN(dpiScale) || float.IsInfinity(dpiScale) || dpiScale <= 0f)
                return DefaultDpiScale;
            if (dpiScale < MinDpiScale) return MinDpiScale;
            if (dpiScale > MaxDpiScale) return MaxDpiScale;
            return dpiScale;
        }

        public static float EffectiveScale(float dpiScale, float uiScale)
        {
            return ClampDpiScale(dpiScale) * AppSettings.ClampUiScale(uiScale);
        }

        public static int DipToPx(float dip, float scale)
        {
            return (int)Math.Round(dip * scale);
        }

        public static int PxToDip(int px, float scale)
        {
            float safeScale = (scale > 0f && !float.IsInfinity(scale)) ? scale : DefaultDpiScale;
            return (int)Math.Round(px / safeScale);
        }

        public static void ComputeWidthBoundsPx(
            int minLogicalWidth,
            int maxLogicalWidth,
            float dpiScale,
            float uiScale,
            out int minPx,
            out int maxPx)
        {
            float eff = EffectiveScale(dpiScale, uiScale);
            minPx = DipToPx(minLogicalWidth, eff);
            maxPx = DipToPx(maxLogicalWidth, eff);
            if (maxPx < minPx) maxPx = minPx;
        }

        public static int ComputeWindowWidthPx(
            int overlayWidthDip,
            int baseWidth,
            int scalePercent,
            int minLogicalWidth,
            int maxLogicalWidth,
            float dpiScale,
            float uiScale)
        {
            float eff = EffectiveScale(dpiScale, uiScale);
            int minPx;
            int maxPx;
            ComputeWidthBoundsPx(minLogicalWidth, maxLogicalWidth, dpiScale, uiScale, out minPx, out maxPx);

            int clampedScalePercent = Math.Max(75, Math.Min(180, scalePercent));
            int width = overlayWidthDip > 0
                ? DipToPx(overlayWidthDip, eff)
                : DipToPx(baseWidth * (clampedScalePercent / 100f), eff);

            return Math.Max(minPx, Math.Min(maxPx, width));
        }
    }
}
