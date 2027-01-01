using System;
using System.IO;
using System.Text;
using AgUsage.Core;
using Xunit;

namespace AgUsage.Tests
{
    [Collection("SettingsStore")]
    public class HoverToPeekPolicyTests
    {
        [Theory]
        [InlineData(0, 102)]
        [InlineData(39, 102)]
        [InlineData(40, 102)]
        [InlineData(50, 128)]
        [InlineData(92, 235)]
        [InlineData(100, 255)]
        [InlineData(150, 255)]
        public void ComputeBaseAlphaByte_ClampsTo40To100PercentRange(int opacityPercent, byte expectedAlpha)
        {
            Assert.Equal(expectedAlpha, HoverToPeekPolicy.ComputeBaseAlphaByte(opacityPercent));
        }

        [Fact]
        public void ComputeTargetAlphaByte_CoversActiveHoverAndNeverExceedsBase()
        {
            byte expectedPeek = (byte)Math.Round(HoverToPeekPolicy.DefaultPeekOpacity * 255.0);
            byte expectedMin = (byte)Math.Round(HoverToPeekPolicy.MinEffectiveOpacity * 255.0);
            Assert.Equal((byte)31, expectedMin);

            // Activo + hover atenua al alfa peek (sin bajar del piso 31)
            byte activeHover = HoverToPeekPolicy.ComputeTargetAlphaByte(92, isHovering: true, isActive: true);
            Assert.Equal(expectedPeek, activeHover);
            Assert.True(activeHover >= expectedMin);
            Assert.True(activeHover < HoverToPeekPolicy.ComputeBaseAlphaByte(92));

            // Activo + sin hover mantiene opacidad base
            Assert.Equal((byte)235, HoverToPeekPolicy.ComputeTargetAlphaByte(92, isHovering: false, isActive: true));

            // Inactivo + hover mantiene opacidad base
            Assert.Equal((byte)235, HoverToPeekPolicy.ComputeTargetAlphaByte(92, isHovering: true, isActive: false));

            // Inactivo + sin hover mantiene opacidad base
            Assert.Equal((byte)235, HoverToPeekPolicy.ComputeTargetAlphaByte(92, isHovering: false, isActive: false));

            // Base muy translucida nunca sube de opacidad
            byte minBase = HoverToPeekPolicy.ComputeBaseAlphaByte(40);
            byte lowBaseTarget = HoverToPeekPolicy.ComputeTargetAlphaByte(40, isHovering: true, isActive: true);
            Assert.True(lowBaseTarget <= minBase);
            Assert.True(lowBaseTarget >= expectedMin);
            Assert.Equal(expectedPeek, HoverToPeekPolicy.ComputeTargetAlphaByte(10, isHovering: true, isActive: true));
        }

        [Fact]
        public void StepAlpha_ConvergesSmoothlyWithoutOvershoot()
        {
            // Bajada desde 235 hasta 56 con paso por defecto (45)
            byte cur = 235;
            cur = HoverToPeekPolicy.StepAlpha(cur, 56);
            Assert.Equal((byte)190, cur);
            cur = HoverToPeekPolicy.StepAlpha(cur, 56);
            Assert.Equal((byte)145, cur);
            cur = HoverToPeekPolicy.StepAlpha(cur, 56);
            Assert.Equal((byte)100, cur);
            cur = HoverToPeekPolicy.StepAlpha(cur, 56);
            Assert.Equal((byte)56, cur);
            cur = HoverToPeekPolicy.StepAlpha(cur, 56);
            Assert.Equal((byte)56, cur);

            // Subida desde 56 hasta 235 con paso por defecto (45)
            cur = HoverToPeekPolicy.StepAlpha(cur, 235);
            Assert.Equal((byte)101, cur);
            cur = HoverToPeekPolicy.StepAlpha(cur, 235);
            Assert.Equal((byte)146, cur);
            cur = HoverToPeekPolicy.StepAlpha(cur, 235);
            Assert.Equal((byte)191, cur);
            cur = HoverToPeekPolicy.StepAlpha(cur, 235);
            Assert.Equal((byte)235, cur);
            cur = HoverToPeekPolicy.StepAlpha(cur, 235);
            Assert.Equal((byte)235, cur);

            // Paso nulo o negativo no mueve
            Assert.Equal((byte)120, HoverToPeekPolicy.StepAlpha(120, 200, maxStep: 0));
            Assert.Equal((byte)120, HoverToPeekPolicy.StepAlpha(120, 50, maxStep: -10));

            // Sin overflow/underflow en extremos con maxStep grande
            Assert.Equal((byte)255, HoverToPeekPolicy.StepAlpha(0, 255, maxStep: int.MaxValue));
            Assert.Equal((byte)0, HoverToPeekPolicy.StepAlpha(255, 0, maxStep: int.MaxValue));
        }

        [Fact]
        public void IsPointInsideRect_UsesInclusiveTopLeftExclusiveBottomRight()
        {
            Assert.True(HoverToPeekPolicy.IsPointInsideRect(100, 200, 100, 200, 400, 500));
            Assert.True(HoverToPeekPolicy.IsPointInsideRect(399, 499, 100, 200, 400, 500));
            Assert.True(HoverToPeekPolicy.IsPointInsideRect(250, 350, 100, 200, 400, 500));

            Assert.False(HoverToPeekPolicy.IsPointInsideRect(99, 200, 100, 200, 400, 500));
            Assert.False(HoverToPeekPolicy.IsPointInsideRect(100, 199, 100, 200, 400, 500));
            Assert.False(HoverToPeekPolicy.IsPointInsideRect(400, 200, 100, 200, 400, 500));
            Assert.False(HoverToPeekPolicy.IsPointInsideRect(100, 500, 100, 200, 400, 500));

            // Rectangulo vacio o invertido
            Assert.False(HoverToPeekPolicy.IsPointInsideRect(10, 10, 10, 10, 10, 20));
            Assert.False(HoverToPeekPolicy.IsPointInsideRect(10, 10, 10, 20, 20, 20));
            Assert.False(HoverToPeekPolicy.IsPointInsideRect(15, 15, 20, 20, 10, 10));

            // Coordenadas negativas multi-monitor
            Assert.True(HoverToPeekPolicy.IsPointInsideRect(-1700, -50, -1920, -100, -1520, 400));
            Assert.False(HoverToPeekPolicy.IsPointInsideRect(-1520, -50, -1920, -100, -1520, 400));
        }

        [Fact]
        public void SettingsStore_HoverToPeek_DefaultsTrueWhenMissing_AndRoundTripsFalse()
        {
            string prevDir = SettingsStore.Dir;
            string tempDir = Path.Combine(Path.GetTempPath(), "AgUsageHoverToPeekTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tempDir);
                SettingsStore.Dir = tempDir;

                string path = Path.Combine(tempDir, "settings.json");
                File.WriteAllText(path, "{\"QuotaRefreshSeconds\":30,\"SnapToEdge\":true}", new UTF8Encoding(false));

                var loaded = SettingsStore.Load();
                Assert.True(loaded.HoverToPeek);

                loaded.HoverToPeek = false;
                SettingsStore.Save(loaded);

                string savedJson = File.ReadAllText(path, Encoding.UTF8);
                Assert.Contains("\"HoverToPeek\":false", savedJson.Replace(" ", ""));

                var reloaded = SettingsStore.Load();
                Assert.False(reloaded.HoverToPeek);

                reloaded.HoverToPeek = true;
                SettingsStore.Save(reloaded);
                Assert.True(SettingsStore.Load().HoverToPeek);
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
