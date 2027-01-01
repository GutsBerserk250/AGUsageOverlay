using System;
using System.IO;
using System.Text;
using AgUsage.Core;
using Xunit;

namespace AgUsage.Tests
{
    [Collection("SettingsStore")]
    public class ClickThroughPolicyTests
    {
        [Fact]
        public void ClickThroughState_InitializesDisabled_AndTransitionsIdempotently()
        {
            var state = new ClickThroughState();
            Assert.False(state.IsEnabled);

            // Idempotent disable / reset from initial false
            Assert.False(state.Disable());
            Assert.False(state.IsEnabled);
            Assert.False(state.ResetOnStartup());
            Assert.False(state.IsEnabled);
            Assert.False(state.Set(false));
            Assert.False(state.IsEnabled);

            // Enable and repeat Enable
            Assert.True(state.Enable());
            Assert.True(state.IsEnabled);
            Assert.False(state.Enable());
            Assert.True(state.IsEnabled);

            // Set(true) idempotent, Set(false) reports change
            Assert.False(state.Set(true));
            Assert.True(state.IsEnabled);
            Assert.True(state.Set(false));
            Assert.False(state.IsEnabled);

            // Toggle returns new state
            Assert.True(state.Toggle());
            Assert.True(state.IsEnabled);
            Assert.False(state.Toggle());
            Assert.False(state.IsEnabled);

            // ResetOnStartup clears enabled state and reports change
            Assert.True(state.Enable());
            Assert.True(state.ResetOnStartup());
            Assert.False(state.IsEnabled);
            Assert.False(state.ResetOnStartup());

            // Disable reports change only when transitioning true -> false
            Assert.True(state.Enable());
            Assert.True(state.Disable());
            Assert.False(state.IsEnabled);
            Assert.False(state.Disable());
        }

        [Fact]
        public void ApplyTransparentExStyle_OnlyModifiesWsExTransparent_PreservingOtherBits()
        {
            const long baseFlags =
                ClickThroughPolicy.WsExLayered |
                ClickThroughPolicy.WsExTopMost |
                ClickThroughPolicy.WsExToolWindow |
                ClickThroughPolicy.WsExNoActivate;

            long withExtraFlag = baseFlags | 0x00000100L;

            long enabled = ClickThroughPolicy.ApplyTransparentExStyle(baseFlags, true);
            Assert.Equal(baseFlags | ClickThroughPolicy.WsExTransparent, enabled);
            Assert.Equal(baseFlags, enabled & ~ClickThroughPolicy.WsExTransparent);
            Assert.NotEqual(0L, enabled & ClickThroughPolicy.WsExTransparent);

            // Idempotent enable
            Assert.Equal(enabled, ClickThroughPolicy.ApplyTransparentExStyle(enabled, true));

            // Disable removes only WS_EX_TRANSPARENT
            long disabled = ClickThroughPolicy.ApplyTransparentExStyle(enabled, false);
            Assert.Equal(baseFlags, disabled);
            Assert.Equal(0L, disabled & ClickThroughPolicy.WsExTransparent);
            Assert.Equal(baseFlags, disabled & baseFlags);

            // Idempotent disable
            Assert.Equal(disabled, ClickThroughPolicy.ApplyTransparentExStyle(disabled, false));

            // Unrelated bits remain completely untouched
            long extraEnabled = ClickThroughPolicy.ApplyTransparentExStyle(withExtraFlag, true);
            Assert.Equal(withExtraFlag | ClickThroughPolicy.WsExTransparent, extraEnabled);
            Assert.Equal(withExtraFlag, ClickThroughPolicy.ApplyTransparentExStyle(extraEnabled, false));

            // High sign bit is preserved
            const long highBit = unchecked((long)0x8000000000000000UL) | baseFlags;
            Assert.Equal(highBit | ClickThroughPolicy.WsExTransparent, ClickThroughPolicy.ApplyTransparentExStyle(highBit, true));
            Assert.Equal(highBit, ClickThroughPolicy.ApplyTransparentExStyle(highBit | ClickThroughPolicy.WsExTransparent, false));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("AG Usage Overlay")]
        [InlineData("• 3 activos · G:82% · C:45% · O:100% · 12.4M")]
        [InlineData("XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX")]
        [InlineData("AG Usage · Estado muy largo que supera el limite de NotifyIcon en Windows 11 con creces")]
        public void FormatNotifyIconText_RespectsMaxLength63_InNormalAndClickThroughModes(string baseText)
        {
            string normal = ClickThroughPolicy.FormatNotifyIconText(baseText, false);
            Assert.False(string.IsNullOrEmpty(normal));
            Assert.True(normal.Length <= ClickThroughPolicy.MaxNotifyIconTextLength,
                "Normal tooltip length " + normal.Length + " exceeded 63: " + normal);

            string clickThrough = ClickThroughPolicy.FormatNotifyIconText(baseText, true);
            Assert.False(string.IsNullOrEmpty(clickThrough));
            Assert.True(clickThrough.Length <= ClickThroughPolicy.MaxNotifyIconTextLength,
                "Click-through tooltip length " + clickThrough.Length + " exceeded 63: " + clickThrough);
            Assert.Contains("Click-through", clickThrough, StringComparison.OrdinalIgnoreCase);

            // Idempotent when called again on already formatted text
            string formattedTwice = ClickThroughPolicy.FormatNotifyIconText(clickThrough, true);
            Assert.Equal(clickThrough, formattedTwice);
        }

        [Fact]
        public void FormatNotifyIconText_HandlesSurrogateBoundaryWithoutBrokenUtf16()
        {
            string baseText = new string('A', ClickThroughPolicy.MaxNotifyIconTextLength - 1) + "\U0001F600" + "tail";
            string normal = ClickThroughPolicy.FormatNotifyIconText(baseText, false);
            Assert.True(normal.Length <= ClickThroughPolicy.MaxNotifyIconTextLength);
            Assert.False(char.IsHighSurrogate(normal[normal.Length - 1]));

            string clickThrough = ClickThroughPolicy.FormatNotifyIconText(
                new string('B', 46) + "\U0001F600" + "extra-text",
                true);
            Assert.True(clickThrough.Length <= ClickThroughPolicy.MaxNotifyIconTextLength);
            Assert.Contains("Click-through", clickThrough, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(clickThrough, c => char.IsHighSurrogate(c));
        }

        [Fact]
        public void FormatMenuItemText_ReflectsHotkeyRegistrationState()
        {
            Assert.Equal("Ctrl+Alt+T", ClickThroughPolicy.ToggleHotkeyLabel);
            Assert.Equal("Modo Click-through (Ctrl+Alt+T)", ClickThroughPolicy.FormatMenuItemText(true));
            Assert.Equal("Modo Click-through (bandeja)", ClickThroughPolicy.FormatMenuItemText(false));
        }

        [Fact]
        public void SettingsStore_LegacyClickThroughTrue_AlwaysLoadsFalse_AndSavePersistsFalse()
        {
            string prevDir = SettingsStore.Dir;
            string tempDir = Path.Combine(Path.GetTempPath(), "AgUsageClickThroughTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tempDir);
                SettingsStore.Dir = tempDir;

                string legacyJson = "{\"QuotaRefreshSeconds\":45,\"ClickThrough\":true,\"SnapToEdge\":false,\"OpacityPercent\":80}";
                string path = Path.Combine(tempDir, "settings.json");
                File.WriteAllText(path, legacyJson, new UTF8Encoding(false));

                var loaded = SettingsStore.Load();
                Assert.False(loaded.ClickThrough);
                Assert.Equal(45, loaded.QuotaRefreshSeconds);
                Assert.False(loaded.SnapToEdge);
                Assert.Equal(80, loaded.OpacityPercent);

                // Even if runtime sets ClickThrough = true and saves, disk must persist false
                loaded.ClickThrough = true;
                SettingsStore.Save(loaded);

                string savedJson = File.ReadAllText(path, Encoding.UTF8);
                Assert.Contains("\"ClickThrough\":false", savedJson.Replace(" ", ""));

                var reloaded = SettingsStore.Load();
                Assert.False(reloaded.ClickThrough);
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
