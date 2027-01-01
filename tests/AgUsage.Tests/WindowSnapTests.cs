using System;
using System.IO;
using System.Text;
using AgUsage.Core;
using Xunit;

namespace AgUsage.Tests
{
    [CollectionDefinition("SettingsStore", DisableParallelization = true)]
    public sealed class SettingsStoreCollection
    {
    }

    [Collection("SettingsStore")]
    public class WindowSnapTests
    {
        private const int WinW = 368;
        private const int WinH = 300;

        public static TheoryData<string, int, int, int, int> TaskbarLayouts =>
            new TheoryData<string, int, int, int, int>
            {
                { "bottom", 0, 0, 1920, 1040 },
                { "top", 0, 40, 1920, 1080 },
                { "left", 48, 0, 1920, 1080 },
                { "right", 0, 0, 1872, 1080 },
            };

        [Theory]
        [MemberData(nameof(TaskbarLayouts))]
        public void SnapAndClamp_SnapsAllFourEdges_AcrossTaskbarPositions(
            string layout, int left, int top, int right, int bottom)
        {
            Assert.NotNull(layout);
            var wa = new RectI(left, top, right, bottom);
            int th = WindowSnapMath.GetSnapThresholdPx(1.0f); // 16 px
            int midX = left + (wa.Width - WinW) / 2;
            int midY = top + (wa.Height - WinH) / 2;
            int rightEdge = right - WinW;
            int bottomEdge = bottom - WinH;

            // Left edge
            Assert.Equal(new PointI(left, midY),
                WindowSnapMath.SnapAndClamp(left + th, midY, WinW, WinH, wa, true, th));
            // Right edge
            Assert.Equal(new PointI(rightEdge, midY),
                WindowSnapMath.SnapAndClamp(rightEdge - th, midY, WinW, WinH, wa, true, th));
            // Top edge
            Assert.Equal(new PointI(midX, top),
                WindowSnapMath.SnapAndClamp(midX, top + th, WinW, WinH, wa, true, th));
            // Bottom edge
            Assert.Equal(new PointI(midX, bottomEdge),
                WindowSnapMath.SnapAndClamp(midX, bottomEdge - th, WinW, WinH, wa, true, th));
        }

        [Theory]
        [MemberData(nameof(TaskbarLayouts))]
        public void SnapAndClamp_SnapsAllFourCorners_AcrossTaskbarPositions(
            string layout, int left, int top, int right, int bottom)
        {
            Assert.NotNull(layout);
            var wa = new RectI(left, top, right, bottom);
            int th = WindowSnapMath.GetSnapThresholdPx(1.0f); // 16 px
            int rightEdge = right - WinW;
            int bottomEdge = bottom - WinH;

            // Top-left
            Assert.Equal(new PointI(left, top),
                WindowSnapMath.SnapAndClamp(left + 10, top + 12, WinW, WinH, wa, true, th));
            // Top-right
            Assert.Equal(new PointI(rightEdge, top),
                WindowSnapMath.SnapAndClamp(rightEdge - 10, top + 12, WinW, WinH, wa, true, th));
            // Bottom-left
            Assert.Equal(new PointI(left, bottomEdge),
                WindowSnapMath.SnapAndClamp(left + 10, bottomEdge - 12, WinW, WinH, wa, true, th));
            // Bottom-right
            Assert.Equal(new PointI(rightEdge, bottomEdge),
                WindowSnapMath.SnapAndClamp(rightEdge - 10, bottomEdge - 12, WinW, WinH, wa, true, th));
        }

        [Fact]
        public void SnapAndClamp_DoesNotSnapOutsideThreshold_OrWhenDisabled()
        {
            var wa = new RectI(0, 0, 1920, 1040);
            int th = 16;
            int rightEdge = wa.Right - WinW;
            int bottomEdge = wa.Bottom - WinH;

            // Exactly thresholdPx + 1 away from every edge: must remain raw
            Assert.Equal(new PointI(th + 1, th + 1),
                WindowSnapMath.SnapAndClamp(th + 1, th + 1, WinW, WinH, wa, true, th));
            Assert.Equal(new PointI(rightEdge - th - 1, bottomEdge - th - 1),
                WindowSnapMath.SnapAndClamp(rightEdge - th - 1, bottomEdge - th - 1, WinW, WinH, wa, true, th));

            // Snap disabled: even 2 px away must stay raw
            Assert.Equal(new PointI(2, 3),
                WindowSnapMath.SnapAndClamp(2, 3, WinW, WinH, wa, false, th));
            Assert.Equal(new PointI(rightEdge - 2, bottomEdge - 3),
                WindowSnapMath.SnapAndClamp(rightEdge - 2, bottomEdge - 3, WinW, WinH, wa, false, th));

            // Zero threshold: skips snap while still clamping
            Assert.Equal(new PointI(0, 4),
                WindowSnapMath.SnapAndClamp(-20, 4, WinW, WinH, wa, true, 0));
        }

        [Fact]
        public void SnapAndClamp_MultiMonitorNegativeCoordinates_AndSeamCrossing()
        {
            var leftMon = new RectI(-1920, 0, 0, 1080);
            var topMon = new RectI(0, -1080, 1920, 0);
            var primary = new RectI(0, 0, 1920, 1040);
            var all = new[] { leftMon, topMon, primary };
            int th = WindowSnapMath.GetSnapThresholdPx(1.0f);

            // Snap on left negative monitor [-1920, 0]
            Assert.Equal(new PointI(-1920, 0),
                WindowSnapMath.SnapAndClamp(-1910, 8, WinW, WinH, leftMon, true, th));
            Assert.Equal(new PointI(-WinW, 1080 - WinH),
                WindowSnapMath.SnapAndClamp(-WinW - 10, 1080 - WinH - 8, WinW, WinH, leftMon, true, th));

            // Snap on top negative monitor [0, -1080]
            Assert.Equal(new PointI(0, -1080),
                WindowSnapMath.SnapAndClamp(6, -1070, WinW, WinH, topMon, true, th));
            Assert.Equal(new PointI(1920 - WinW, -WinH),
                WindowSnapMath.SnapAndClamp(1920 - WinW - 6, -WinH - 8, WinW, WinH, topMon, true, th));

            // Seam crossing: moving from left monitor across x=0 into primary monitor
            var selectedOnLeft = WindowSnapMath.SelectMonitorWorkArea(-200, 200, WinW, WinH, all, primary);
            Assert.Equal(leftMon, selectedOnLeft);
            Assert.Equal(new PointI(0, 200),
                WindowSnapMath.SnapAndClamp(-10, 200, WinW, WinH, primary, false, th));

            // Moving right-to-left across x=0 into left monitor
            var selectedOnPrimary = WindowSnapMath.SelectMonitorWorkArea(200, 200, WinW, WinH, all, primary);
            Assert.Equal(primary, selectedOnPrimary);
            Assert.Equal(new PointI(-WinW, 200),
                WindowSnapMath.SnapAndClamp(-WinW + 10, 200, WinW, WinH, leftMon, false, th));
        }

        [Theory]
        [InlineData(1.0f, 16)]
        [InlineData(1.25f, 20)]
        [InlineData(1.5f, 24)]
        [InlineData(0.0f, 16)]
        [InlineData(float.NaN, 16)]
        [InlineData(float.PositiveInfinity, 16)]
        public void GetSnapThresholdPx_ScalesWithDpi(float dpiScale, int expectedPx)
        {
            Assert.Equal(expectedPx, WindowSnapMath.GetSnapThresholdPx(dpiScale));
        }

        [Fact]
        public void ClampAndSnap_WindowLargerThanWorkArea_AnchorsToTopLeft()
        {
            var smallWa = new RectI(-800, 50, -500, 250); // 300x200
            Assert.Equal(new PointI(-800, 50),
                WindowSnapMath.ClampToWorkArea(-700, 120, WinW, WinH, smallWa));
            Assert.Equal(new PointI(-800, 50),
                WindowSnapMath.SnapAndClamp(-700, 120, WinW, WinH, smallWa, true, 16));

            // Wider only
            var narrowWa = new RectI(10, 20, 310, 900); // 300x880
            Assert.Equal(new PointI(10, 200),
                WindowSnapMath.ClampToWorkArea(80, 200, WinW, WinH, narrowWa));

            // Taller only
            var shortWa = new RectI(10, 20, 1200, 220); // 1190x200
            Assert.Equal(new PointI(150, 20),
                WindowSnapMath.ClampToWorkArea(150, 120, WinW, WinH, shortWa));
        }

        [Fact]
        public void SelectMonitorWorkArea_And_IsVisibleOnAnyMonitor_HandleConnectedAndDisconnected()
        {
            var primary = new RectI(0, 0, 1920, 1040);
            var secondary = new RectI(-1920, 0, 0, 1080);

            // Secondary connected: preserves secondary monitor
            var connected = new[] { primary, secondary };
            Assert.True(WindowSnapMath.IsVisibleOnAnyMonitor(-1500, 200, WinW, WinH, connected));
            Assert.Equal(secondary,
                WindowSnapMath.SelectMonitorWorkArea(-1500, 200, WinW, WinH, connected, primary));

            // Center outside all monitors but overlapping secondary edge -> picks secondary
            Assert.Equal(secondary,
                WindowSnapMath.SelectMonitorWorkArea(-2150, 200, WinW, WinH, connected, primary));

            // Secondary disconnected: falls back to primary and reports not visible
            var onlyPrimary = new[] { primary };
            Assert.False(WindowSnapMath.IsVisibleOnAnyMonitor(-1500, 200, WinW, WinH, onlyPrimary));
            Assert.Equal(primary,
                WindowSnapMath.SelectMonitorWorkArea(-1500, 200, WinW, WinH, onlyPrimary, primary));

            // Overlap below minOverlapPx (10 px < 32 px) is considered off-screen
            Assert.False(WindowSnapMath.IsVisibleOnAnyMonitor(1910, 200, WinW, WinH, onlyPrimary, 32));
            Assert.True(WindowSnapMath.IsVisibleOnAnyMonitor(1888, 200, WinW, WinH, onlyPrimary, 32));

            // Small window fully inside monitor remains visible even when smaller than minOverlapPx
            Assert.True(WindowSnapMath.IsVisibleOnAnyMonitor(100, 100, 120, 20, onlyPrimary, 32));

            // Empty / null monitor list
            Assert.False(WindowSnapMath.IsVisibleOnAnyMonitor(100, 100, WinW, WinH, Array.Empty<RectI>()));
            Assert.False(WindowSnapMath.IsVisibleOnAnyMonitor(100, 100, WinW, WinH, null));
            Assert.Equal(primary,
                WindowSnapMath.SelectMonitorWorkArea(-1500, 200, WinW, WinH, null, primary));
        }

        [Fact]
        public void SettingsStore_SnapToEdge_DefaultsTrueForLegacyJson_AndRoundTripsFalse()
        {
            string prevDir = SettingsStore.Dir;
            string tempDir = Path.Combine(Path.GetTempPath(), "AgUsageSnapTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tempDir);
                SettingsStore.Dir = tempDir;

                // Legacy v1.4.1 JSON without SnapToEdge key -> defaults to true
                string legacyJson = "{\"QuotaRefreshSeconds\":30,\"ClickThrough\":false,\"OverlayX\":120,\"OverlayY\":80,\"HasSavedPosition\":true}";
                File.WriteAllText(Path.Combine(tempDir, "settings.json"), legacyJson, new UTF8Encoding(false));

                var loadedLegacy = SettingsStore.Load();
                Assert.True(loadedLegacy.SnapToEdge);

                // Save SnapToEdge = false and reload -> persists false
                loadedLegacy.SnapToEdge = false;
                SettingsStore.Save(loadedLegacy);

                var reloaded = SettingsStore.Load();
                Assert.False(reloaded.SnapToEdge);
            }
            finally
            {
                SettingsStore.Dir = prevDir;
                try
                {
                    if (Directory.Exists(tempDir))
                        Directory.Delete(tempDir, true);
                }
                catch { }
            }
        }
    }
}
