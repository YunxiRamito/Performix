// Global low-level keyboard hook for WinUI 3.
// Keeps the same public constructor signature as the WPF KeyboardHook so
// MainWindow.xaml.cs compiles unmodified.

using System;
using System.Runtime.InteropServices;

namespace PreySense.Frontend.Services
{
    public sealed class KeyboardHook : IDisposable
    {
        // VKey constants
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYUP = 0x0105;

        // ── Predator key (the Acer logo key above the number row) ────────────────
        // Hardware path: scan code E0 75. The low-level hook receives it as
        //   vk=0xFF  scan=0x75  flags=LLKHF_EXTENDED
        // measured 5/5 on this machine (docs\predator-key-capture.txt:22-26). Match the
        // scan code, never a virtual key: 0xFF is not a VK Windows ever assigns, and the
        // old VK_PREDATOR = 0xCC could only match synthetic keybd_event injection.
        private const uint ScanPredator = 0x75;
        private const uint LLKHF_EXTENDED = 0x01;

        /// <summary>
        /// Synthetic virtual key that no hardware sends; kept only so docs\s1-verify.ps1 and
        /// UI automation can still drive "Predator key pressed" through keybd_event(0xCC).
        /// </summary>
        private const uint VkPredatorInjected = 0xCC;

        // REMOVED as dead code (this machine, PH317-55):
        //   VK_MODE_KEY = 0xC3  (this fork) and SC_MODE_KEY = 0x85 (the WPF fork) are PHN16
        //   scan codes that never arrive here.
        //   The chassis mode / Turbo key is not a keyboard event at all: it is an ACPI-WMI
        //   extrinsic event (root\wmi:APGeEvent), consumed by Services\AcerHotkeyWatcher.cs.
        //   docs\KEY-EVENT-SOURCES.md §4 "id 错了" and §7 待实测 #1/#2.

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto)] private static extern IntPtr GetModuleHandle(string? lpModuleName);

        private readonly Action _onPredatorSensePressed;
        private readonly Action<int>? _onPredatorNumberPressed;
        private readonly Action? _onPredatorRPressed;
        private readonly Action<int>? _onKeyboardBrightnessDelta;
        private GCHandle _callbackRoot;
        private IntPtr _hookHandle = IntPtr.Zero;
        private bool _disposed;

        private const long PredatorHoldTimeoutMs = 3000;
        private const long BrightnessHoldTimeoutMs = 500;

        private bool _predatorDown;  // tracks whether the Predator key is held
        private long _predatorDownTick;
        private bool _brightnessKeyDown;
        private long _brightnessKeyDownTick;

        public KeyboardHook(
            Action onPredatorSensePressed,
            Action<int>? onPredatorNumberPressed = null,
            Action? onPredatorRPressed = null,
            Action? onModeKeyPressed = null,
            Action<int>? onKeyboardBrightnessDelta = null)
        {
            _onPredatorSensePressed = onPredatorSensePressed;
            _onPredatorNumberPressed = onPredatorNumberPressed;
            _onPredatorRPressed = onPredatorRPressed;
            _onKeyboardBrightnessDelta = onKeyboardBrightnessDelta;

            // onModeKeyPressed is kept only for source compatibility with ShellServices: no
            // keyboard event produces the chassis mode key on this machine (see the block
            // above), so this hook will never invoke it.
            _ = onModeKeyPressed;

            LowLevelKeyboardProc callback = HookCallback;
            _callbackRoot = GCHandle.Alloc(callback);
            try
            {
                _hookHandle = SetWindowsHookEx(WH_KEYBOARD_LL, callback, GetModuleHandle(null), 0);
            }
            finally
            {
                if (_hookHandle == IntPtr.Zero) _callbackRoot.Free();
            }
        }

        /// <summary>True when SetWindowsHookEx returned a hook handle (used by the S1 trace log).</summary>
        internal bool IsInstalled => _hookHandle != IntPtr.Zero;

        /// <summary>
        /// Scan-code match for the Predator key. The injected VK is the second branch so the
        /// automation path keeps working without weakening the hardware match.
        /// </summary>
        private static bool IsPredatorKey(KBDLLHOOKSTRUCT kb) =>
            (kb.scanCode == ScanPredator && (kb.flags & LLKHF_EXTENDED) != 0)
            || kb.vkCode == VkPredatorInjected;

        /// <summary>
        /// Matches Acer Predator keyboard-backlight hotkeys arriving through WH_KEYBOARD_LL
        /// (Fn+F9/F10 on PH317-55 and Fn+F11/F12 or HID illumination usages on newer models).
        /// Only matches vendor/unmapped virtual keys (0xFF/0x00) so normal F9–F12 stay untouched.
        /// </summary>
        public static bool TryGetKeyboardBrightnessDelta(uint vkCode, uint scanCode, out int delta)
        {
            delta = 0;
            if (vkCode is not (0xFF or 0x00))
                return false;
            if (scanCode is 0x43 or 0x57 or 0x7A or 0x7D or 0x8B)
            {
                delta = -1;
                return true;
            }
            if (scanCode is 0x44 or 0x58 or 0x79 or 0x7C or 0x8C)
            {
                delta = 1;
                return true;
            }
            return false;
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (!_disposed && nCode >= 0 && lParam != IntPtr.Zero)
            {
                try { if (HandleKey(wParam, lParam)) return (IntPtr)1; }
                catch (Exception)
                {
                    // Shutdown may already have taken down the shell dispatcher. Never
                    // unwind through user32, and fail open so other applications get the key.
                    _predatorDown = _brightnessKeyDown = false;
                }
            }
            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        private bool HandleKey(IntPtr wParam, IntPtr lParam)
        {
            var kb = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            int message = (int)wParam;
            bool down = message == WM_KEYDOWN || message == WM_SYSKEYDOWN;
            bool up = message == WM_KEYUP || message == WM_SYSKEYUP;
            bool isPredator = IsPredatorKey(kb);

            // If a key-up was missed (UAC desktop, lock screen, hook drop), never leave
            // _predatorDown stuck true and swallowing global 1–5 / R keys.
            if (_predatorDown && Environment.TickCount64 - _predatorDownTick > PredatorHoldTimeoutMs)
                _predatorDown = false;
            if (_brightnessKeyDown && Environment.TickCount64 - _brightnessKeyDownTick > BrightnessHoldTimeoutMs)
                _brightnessKeyDown = false;

            if (_onKeyboardBrightnessDelta is not null &&
                TryGetKeyboardBrightnessDelta(kb.vkCode, kb.scanCode, out int brightnessDelta))
            {
                if (down && !_brightnessKeyDown)
                {
                    _brightnessKeyDown = true;
                    _brightnessKeyDownTick = Environment.TickCount64;
                    try { _onKeyboardBrightnessDelta(brightnessDelta); }
                    catch { }
                }
                else if (up)
                {
                    _brightnessKeyDown = false;
                }
                // Fall through to CallNextHookEx so firmware/other listeners aren't blocked.
            }

            if (down && isPredator)
            {
                _predatorDownTick = Environment.TickCount64;
                if (!_predatorDown)
                {
                    _predatorDown = true;
                    _onPredatorSensePressed?.Invoke();
                }
                return true; // consume
            }

            if (down && _predatorDown)
            {
                // Predator + 1–5 → mode shortcut
                if (kb.vkCode >= (uint)'1' && kb.vkCode <= (uint)'5')
                {
                    _onPredatorNumberPressed?.Invoke((int)(kb.vkCode - (uint)'0'));
                    return true;
                }
                // Predator + R → overlay toggle
                if (kb.vkCode == (uint)'R')
                {
                    _onPredatorRPressed?.Invoke();
                    return true;
                }
            }

            // Clear the held state on either key-up message (E0 75 reports both).
            if (up && isPredator) _predatorDown = false;
            return false;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            // Windows can still call the hook when removal fails. Keep its delegate
            // rooted and inert in that case rather than leaving a dangling callback.
            if (_hookHandle != IntPtr.Zero && UnhookWindowsHookEx(_hookHandle))
            {
                _hookHandle = IntPtr.Zero;
                _callbackRoot.Free();
            }
        }
    }
}
