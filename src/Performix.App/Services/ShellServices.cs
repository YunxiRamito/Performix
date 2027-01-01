// Shell-owned background services: tray icon, Predator hotkeys, HID arrival watcher,
// idle memory trimmer.
//
// Why they are not in the window (WINUI3-MIGRATION.md S1 risk ①): the window's lifetime is
// "hide to tray / show again", so anything that must survive a hide has to be owned by
// something with a longer life than a single visibility cycle. The shell window reacts to
// events; it does not own the native plumbing.
//
// The physical Predator key uses E0 75. The test VK 0xCC is kept for automation.
// The chassis Turbo button is handled separately from the keyboard.

using Microsoft.UI.Dispatching;
using PreySense.Frontend.Services;
using System;

namespace Predex.WinUI.Services
{
    internal sealed class ShellServices : IDisposable
    {
        private readonly MemoryManager _memory;
        private TrayIconManager? _tray;
        private KeyboardHook? _hook;
        private HidDeviceArrivalWatcher? _hid;
        private bool _disposed;

        public bool TrayIconCreated => _tray?.IsCreated == true;
        public bool KeyboardHookInstalled => _hook?.IsInstalled == true;
        public bool HidWatcherCreated => _hid is not null;

        /// <summary>Open the Performix window from the tray.</summary>
        public event Action? OpenRequested;
        /// <summary>Show an existing shell page without invoking any hardware action.</summary>
        public event Action<string>? PageRequested;
        /// <summary>Tray icon left-clicked: show the window, or hide it when it is visible.</summary>
        public event Action? TrayToggleRequested;
        public event Action? DisplayMetricsChanged;
        /// <summary>Predator key pressed (toggle window visibility).</summary>
        public event Action? ToggleRequested;
        /// <summary>Tray menu Quit.</summary>
        public event Action? QuitRequested;
        /// <summary>Predator + R (overlay toggle).</summary>
        public event Action? OverlayToggleRequested;
        /// <summary>Fn mode-cycle key.</summary>
        public event Action? ModeKeyPressed;
        /// <summary>Predator + 1..5 → Acer mode byte.</summary>
        public event Action<byte>? ModeShortcutRequested;
        /// <summary>Fn keyboard-backlight brightness step (-1 dimmer, +1 brighter).</summary>
        public event Action<int>? KeyboardBrightnessStepRequested;

        public ShellServices(IntPtr hWnd, DispatcherQueue queue)
        {
            _memory = new MemoryManager(queue);

            try
            {
                _tray = new TrayIconManager(
                    hWnd,
                    onOpen: () => OpenRequested?.Invoke(),
                    onQuit: () => QuitRequested?.Invoke(),
                    onLeftClick: () => TrayToggleRequested?.Invoke());
                _tray.PageRequested += tag => PageRequested?.Invoke(tag);
                _tray.DisplayMetricsChanged += () => DisplayMetricsChanged?.Invoke();
            }
            catch (Exception ex) { ShellLog.Write("tray", $"init failed: {ex.Message}"); }

            try { _hid = new HidDeviceArrivalWatcher(hWnd); }
            catch (Exception ex) { ShellLog.Write("hid", $"init failed: {ex.Message}"); }

            try
            {
                _hook = new KeyboardHook(
                    onPredatorSensePressed: () => ToggleRequested?.Invoke(),
                    onPredatorNumberPressed: n =>
                    {
                        byte mode = n switch
                        {
                            1 => 0x06, // Eco
                            2 => 0x00, // Quiet
                            3 => 0x01, // Balanced
                            4 => 0x04, // Performance
                            5 => 0x05, // Turbo
                            _ => 0xFF
                        };
                        if (mode != 0xFF) ModeShortcutRequested?.Invoke(mode);
                    },
                    onPredatorRPressed: () => OverlayToggleRequested?.Invoke(),
                    onModeKeyPressed: () => ModeKeyPressed?.Invoke(),
                    onKeyboardBrightnessDelta: delta => KeyboardBrightnessStepRequested?.Invoke(delta));
            }
            catch (Exception ex) { ShellLog.Write("hook", $"init failed: {ex.Message}"); }

            ShellLog.Write("shell",
                $"services ready tray={TrayIconCreated} hook={KeyboardHookInstalled} hid={HidWatcherCreated}");
        }

        public void NotifyWindowShown()
        {
            _memory.OnWindowShown();
            OverlayBridge.StartIfNeeded();
        }

        public void NotifyWindowHidden() => _memory.OnWindowHidden();

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _hook?.Dispose(); } catch { }
            try { _hid?.Dispose(); } catch { }
            try { _tray?.Dispose(); } catch { }
            try { _memory.Dispose(); } catch { }
            try { OverlayBridge.Dispose(); } catch { }
        }
    }
}
