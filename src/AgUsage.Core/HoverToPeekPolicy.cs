using System;

namespace AgUsage.Core
{
    /// <summary>
    /// Pure opacity fading and Win32 cursor hit-testing policy for Hover-to-Peek
    /// while click-through (WS_EX_TRANSPARENT) is enabled (net48 + net8.0).
    /// </summary>
    public static class HoverToPeekPolicy
    {
        public const double DefaultPeekOpacity = 0.22;
        public const double MinEffectiveOpacity = 0.12;
        public const int PollIntervalMs = 50;
        public const int FadeStepAlpha = 45;

        private const int MinOpacityPercent = 40;
        private const int MaxOpacityPercent = 100;

        public static byte ComputeBaseAlphaByte(int opacityPercent)
        {
            int clamped = opacityPercent < MinOpacityPercent
                ? MinOpacityPercent
                : (opacityPercent > MaxOpacityPercent ? MaxOpacityPercent : opacityPercent);
            return (byte)Math.Round(clamped * 255.0 / 100.0);
        }

        public static byte ComputeTargetAlphaByte(int opacityPercent, bool isHovering, bool isActive)
        {
            byte baseAlpha = ComputeBaseAlphaByte(opacityPercent);
            if (!isActive || !isHovering)
                return baseAlpha;

            byte peekAlpha = (byte)Math.Round(DefaultPeekOpacity * 255.0);
            byte minAlpha = (byte)Math.Round(MinEffectiveOpacity * 255.0);
            int target = Math.Min(baseAlpha, peekAlpha);
            if (target < minAlpha)
                target = minAlpha;
            return (byte)target;
        }

        public static byte StepAlpha(byte currentAlpha, byte targetAlpha, int maxStep = FadeStepAlpha)
        {
            if (currentAlpha == targetAlpha || maxStep <= 0)
                return currentAlpha;

            int step = maxStep > 255 ? 255 : maxStep;
            if (currentAlpha < targetAlpha)
            {
                int next = currentAlpha + step;
                return next >= targetAlpha ? targetAlpha : (byte)next;
            }

            int down = currentAlpha - step;
            return down <= targetAlpha ? targetAlpha : (byte)down;
        }

        public static bool IsPointInsideRect(int px, int py, int left, int top, int right, int bottom)
        {
            if (right <= left || bottom <= top)
                return false;
            return px >= left && px < right && py >= top && py < bottom;
        }
    }
}
