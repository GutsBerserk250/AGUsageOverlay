using System;
using AgUsage.Core;
using Xunit;

namespace AgUsage.Tests
{
    public sealed class DpiScalingTests
    {
        [Theory]
        [InlineData(0.75f, 0.75f)]
        [InlineData(1.0f, 1.0f)]
        [InlineData(1.25f, 1.25f)]
        [InlineData(1.5f, 1.5f)]
        [InlineData(2.0f, 2.0f)]
        [InlineData(4.0f, 4.0f)]
        [InlineData(0.5f, 0.75f)]
        [InlineData(0.0f, 1.0f)]
        [InlineData(-1.25f, 1.0f)]
        [InlineData(4.5f, 4.0f)]
        [InlineData(10.0f, 4.0f)]
        public void ClampDpiScale_ClampsValidRangeAndRejectsInvalid(float input, float expected)
        {
            Assert.Equal(expected, DpiScaleMath.ClampDpiScale(input));
        }

        [Fact]
        public void ClampDpiScale_RejectsNaNAndInfinity()
        {
            Assert.Equal(DpiScaleMath.DefaultDpiScale, DpiScaleMath.ClampDpiScale(float.NaN));
            Assert.Equal(DpiScaleMath.DefaultDpiScale, DpiScaleMath.ClampDpiScale(float.PositiveInfinity));
            Assert.Equal(DpiScaleMath.DefaultDpiScale, DpiScaleMath.ClampDpiScale(float.NegativeInfinity));
        }

        [Theory]
        [InlineData(1.0f, 0.85f, 0.85f)]
        [InlineData(1.0f, 1.0f, 1.0f)]
        [InlineData(1.0f, 1.25f, 1.25f)]
        [InlineData(1.25f, 0.85f, 1.0625f)]
        [InlineData(1.25f, 1.0f, 1.25f)]
        [InlineData(1.25f, 1.25f, 1.5625f)]
        [InlineData(1.5f, 0.85f, 1.275f)]
        [InlineData(1.5f, 1.0f, 1.5f)]
        [InlineData(1.5f, 1.25f, 1.875f)]
        [InlineData(2.0f, 0.85f, 1.7f)]
        [InlineData(2.0f, 1.0f, 2.0f)]
        [InlineData(2.0f, 1.25f, 2.5f)]
        public void EffectiveScale_MultipliesClampedDpiAndUiScale(float dpiScale, float uiScale, float expected)
        {
            Assert.Equal(expected, DpiScaleMath.EffectiveScale(dpiScale, uiScale), 5);
        }

        [Fact]
        public void EffectiveScale_ClampsInvalidInputs()
        {
            Assert.Equal(1.0f, DpiScaleMath.EffectiveScale(float.NaN, float.NaN), 5);
            Assert.Equal(0.75f * 0.85f, DpiScaleMath.EffectiveScale(0.2f, 0.1f), 5);
            Assert.Equal(4.0f * 1.25f, DpiScaleMath.EffectiveScale(8.0f, 3.0f), 5);
        }

        [Theory]
        [InlineData(260, 1.0f)]
        [InlineData(368, 1.0f)]
        [InlineData(460, 1.0f)]
        [InlineData(260, 1.25f)]
        [InlineData(368, 1.25f)]
        [InlineData(680, 1.25f)]
        [InlineData(260, 1.5f)]
        [InlineData(368, 1.5f)]
        [InlineData(680, 1.5f)]
        public void DipToPxAndPxToDip_RoundTripsCleanly(int dip, float scale)
        {
            int px = DpiScaleMath.DipToPx(dip, scale);
            Assert.Equal((int)Math.Round(dip * scale), px);
            Assert.Equal(dip, DpiScaleMath.PxToDip(px, scale));
        }

        [Fact]
        public void PxToDip_InvalidScaleFallsBackToUnity()
        {
            Assert.Equal(368, DpiScaleMath.PxToDip(368, 0f));
            Assert.Equal(368, DpiScaleMath.PxToDip(368, -1.5f));
            Assert.Equal(368, DpiScaleMath.PxToDip(368, float.NaN));
            Assert.Equal(368, DpiScaleMath.PxToDip(368, float.PositiveInfinity));
        }

        [Theory]
        [InlineData(1.0f, 1.0f, 260, 680)]
        [InlineData(1.25f, 1.0f, 325, 850)]
        [InlineData(1.5f, 1.0f, 390, 1020)]
        [InlineData(1.25f, 1.25f, 406, 1062)]
        [InlineData(1.5f, 0.85f, 332, 867)]
        public void ComputeWidthBoundsPx_ScalesMinAndMaxAtEachDpi(float dpiScale, float uiScale, int expectedMin, int expectedMax)
        {
            int minPx;
            int maxPx;
            DpiScaleMath.ComputeWidthBoundsPx(260, 680, dpiScale, uiScale, out minPx, out maxPx);

            Assert.Equal(expectedMin, minPx);
            Assert.Equal(expectedMax, maxPx);
        }

        [Theory]
        [InlineData(0, 368, 100, 1.0f, 1.0f, 368)]
        [InlineData(0, 368, 100, 1.25f, 1.0f, 460)]
        [InlineData(0, 368, 100, 1.5f, 1.0f, 552)]
        [InlineData(460, 368, 100, 1.0f, 1.0f, 460)]
        [InlineData(460, 368, 100, 1.25f, 1.0f, 575)]
        [InlineData(460, 368, 100, 1.5f, 1.0f, 690)]
        [InlineData(100, 368, 100, 1.25f, 1.0f, 325)]
        [InlineData(999, 368, 100, 1.5f, 1.0f, 1020)]
        [InlineData(0, 368, 50, 1.0f, 1.0f, 276)]
        [InlineData(0, 368, 250, 1.0f, 1.0f, 662)]
        [InlineData(0, 368, 100, 1.25f, 1.25f, 575)]
        [InlineData(0, 368, 100, 1.5f, 0.85f, 469)]
        public void ComputeWindowWidthPx_RespectsDipWidthScalePercentAndBounds(
            int overlayWidthDip,
            int baseWidth,
            int scalePercent,
            float dpiScale,
            float uiScale,
            int expectedPx)
        {
            int actual = DpiScaleMath.ComputeWindowWidthPx(overlayWidthDip, baseWidth, scalePercent, 260, 680, dpiScale, uiScale);
            Assert.Equal(expectedPx, actual);
        }
    }
}
