// Idle-time memory trimmer.
// When the popup has been hidden for IdleTrimDelay, performs a lightweight
// background GC and releases the working set back to the OS without ever
// blocking the UI thread or keyboard hotkeys.
// This keeps Predex's RAM footprint near ~25–35 MB while in the tray.

using Microsoft.UI.Dispatching;
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Predex.WinUI.Services
{
    public sealed class MemoryManager : IDisposable
    {
        // How long after the window hides before we trim memory.
        private static readonly TimeSpan IdleTrimDelay = TimeSpan.FromSeconds(8);

        [DllImport("kernel32.dll")]
        private static extern bool SetProcessWorkingSetSize(
            IntPtr hProcess, nint minWorkingSet, nint maxWorkingSet);

        private static int _trimming;

        private readonly DispatcherQueueTimer _timer;
        private DateTime _hiddenAt = DateTime.MinValue;
        private bool _pendingTrim;
        private bool _disposed;

        public MemoryManager(DispatcherQueue queue)
        {
            _timer = queue.CreateTimer();
            _timer.Interval = TimeSpan.FromSeconds(4);
            _timer.IsRepeating = true;
            _timer.Tick += OnTimerTick;
        }

        // Call when the popup window becomes hidden.
        public void OnWindowHidden()
        {
            if (_disposed) return;
            _hiddenAt = DateTime.UtcNow;
            _pendingTrim = true;
            _timer.Start();
        }

        // Call when the popup window becomes visible.
        public void OnWindowShown()
        {
            if (_disposed) return;
            _pendingTrim = false;
            _timer.Stop();
        }

        private void OnTimerTick(DispatcherQueueTimer _, object __)
        {
            if (_disposed || !_pendingTrim) { _timer.Stop(); return; }
            if (DateTime.UtcNow - _hiddenAt < IdleTrimDelay) return;

            _pendingTrim = false;
            _timer.Stop();
            TrimNow();
        }

        // Can be called manually from tests or diagnostics.
        // Runs off the UI thread with single-flight protection so hiding the window
        // or releasing pages never stalls the dispatcher or global hotkeys.
        public static void TrimNow()
        {
            if (Interlocked.CompareExchange(ref _trimming, 1, 0) != 0)
                return;

            _ = Task.Run(() =>
            {
                try
                {
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: false);
                    using Process current = Process.GetCurrentProcess();
                    SetProcessWorkingSetSize(current.Handle, -1, -1);
                }
                catch
                {
                    // Best-effort memory trim must never take down the process.
                }
                finally
                {
                    Interlocked.Exchange(ref _trimming, 0);
                }
            });
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Stop();
            _timer.Tick -= OnTimerTick;
        }
    }
}
