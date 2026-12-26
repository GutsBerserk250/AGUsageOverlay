using System;
using System.Runtime.InteropServices;
using AgUsage.Core;

namespace AgUsage.Overlay
{
    internal sealed class KeyboardHook : IDisposable
    {
        private readonly NativeMethods.LowLevelKeyboardProc _proc;
        private readonly Action _onToggle;
        private IntPtr _hookId = IntPtr.Zero;
        private volatile HotkeyMode _mode = HotkeyMode.PlusAny;
        private volatile bool _swallow = false;
        private bool _oemPlusDown;
        private bool _numpadPlusDown;
        private long _oemPlusDownTick;
        private long _numpadPlusDownTick;
        private bool _disposed;

        public KeyboardHook(HotkeyMode mode, bool swallow, Action onToggle)
        {
            _mode = mode;
            _swallow = swallow;
            _onToggle = onToggle;
            // Keep delegate pinned in a field so GC never collects it while hook is active.
            _proc = HookCallback;
        }

        public bool IsInstalled => _hookId != IntPtr.Zero;

        public void UpdateSettings(HotkeyMode mode, bool swallow)
        {
            _mode = mode;
            _swallow = swallow;
        }

        public bool Install()
        {
            if (_disposed || _hookId != IntPtr.Zero) return _hookId != IntPtr.Zero;

            IntPtr hMod = NativeMethods.GetModuleHandle(null);
            _hookId = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _proc, hMod, 0);
            if (_hookId == IntPtr.Zero)
            {
                // Fallback for hosts where hMod=Zero is accepted
                _hookId = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _proc, IntPtr.Zero, 0);
            }
            return _hookId != IntPtr.Zero;
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && lParam != IntPtr.Zero)
            {
                int msg = wParam.ToInt32();
                bool isDown = msg == NativeMethods.WM_KEYDOWN || msg == NativeMethods.WM_SYSKEYDOWN;
                bool isUp = msg == NativeMethods.WM_KEYUP || msg == NativeMethods.WM_SYSKEYUP;

                if (isDown || isUp)
                {
                    var info = (NativeMethods.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(
                        lParam, typeof(NativeMethods.KBDLLHOOKSTRUCT));

                    bool injected = (info.flags & (NativeMethods.LLKHF_INJECTED | NativeMethods.LLKHF_LOWER_IL_INJECTED)) != 0;
                    if (!injected)
                    {
                        int vk = unchecked((int)info.vkCode);
                        if (vk == NativeMethods.VK_OEM_PLUS || vk == NativeMethods.VK_ADD)
                        {
                            long nowMs = Environment.TickCount & 0x7FFFFFFF;
                            if (isUp)
                            {
                                if (vk == NativeMethods.VK_OEM_PLUS) _oemPlusDown = false;
                                else _numpadPlusDown = false;
                            }
                            else
                            {
                                bool wasDown = vk == NativeMethods.VK_OEM_PLUS ? _oemPlusDown : _numpadPlusDown;
                                long prevTick = vk == NativeMethods.VK_OEM_PLUS ? _oemPlusDownTick : _numpadPlusDownTick;
                                // If >1.5s elapsed since last down event, prior key-up was missed (e.g. elevated window): do not treat as repeat.
                                long elapsed = (nowMs - prevTick) & 0x7FFFFFFF;
                                bool isRepeat = wasDown && elapsed < 1500;

                                if (vk == NativeMethods.VK_OEM_PLUS)
                                {
                                    _oemPlusDown = true;
                                    _oemPlusDownTick = nowMs;
                                }
                                else
                                {
                                    _numpadPlusDown = true;
                                    _numpadPlusDownTick = nowMs;
                                }

                                if (MatchesMode(vk, _mode))
                                {
                                    if (!isRepeat)
                                    {
                                        try { _onToggle?.Invoke(); } catch { }
                                    }
                                    if (_swallow)
                                    {
                                        return new IntPtr(1);
                                    }
                                }
                            }
                        }
                    }
                }
            }

            return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        private static bool MatchesMode(int vk, HotkeyMode mode)
        {
            bool ctrl = IsKeyDown(NativeMethods.VK_CONTROL) || IsKeyDown(NativeMethods.VK_LCONTROL) || IsKeyDown(NativeMethods.VK_RCONTROL);
            bool alt = IsKeyDown(NativeMethods.VK_MENU) || IsKeyDown(NativeMethods.VK_LMENU) || IsKeyDown(NativeMethods.VK_RMENU);
            bool win = IsKeyDown(NativeMethods.VK_LWIN) || IsKeyDown(NativeMethods.VK_RWIN);

            switch (mode)
            {
                case HotkeyMode.PlusAny:
                    // Allow Shift (needed for '+' on US keyboards), reject Ctrl/Alt/Win so zoom shortcuts stay intact.
                    return !ctrl && !alt && !win && (vk == NativeMethods.VK_OEM_PLUS || vk == NativeMethods.VK_ADD);

                case HotkeyMode.NumpadPlus:
                    return !ctrl && !alt && !win && vk == NativeMethods.VK_ADD;

                case HotkeyMode.CtrlPlus:
                    return ctrl && !alt && !win && (vk == NativeMethods.VK_OEM_PLUS || vk == NativeMethods.VK_ADD);

                case HotkeyMode.AltPlus:
                    return alt && !ctrl && !win && (vk == NativeMethods.VK_OEM_PLUS || vk == NativeMethods.VK_ADD);

                default:
                    return false;
            }
        }

        private static bool IsKeyDown(int vk)
        {
            return (NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_hookId != IntPtr.Zero)
            {
                try { NativeMethods.UnhookWindowsHookEx(_hookId); } catch { }
                _hookId = IntPtr.Zero;
            }
        }
    }
}
