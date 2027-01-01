using System.Diagnostics;
using System.Text.Json;
using PreySense.Core.Diagnostics;
using PreySense.Core.Mcp;

namespace PreySense.Core.Hardware;

internal static class TurboHardware
{
    // Always enter and leave on one thread. Never launch XtuBridge inside this scope.
    internal static void Exclusive(Action<PawnIntelSession> work)
    {
        if (!PawnIntelSession.IsValidatedLaptop())
            throw new InvalidOperationException("Requires Acer Predator PH317-55 with i9-11900H.");
        using var mutex = new Mutex(false, @"Local\Performix.IntelXtu.Tuning");
        try
        {
            if (!mutex.WaitOne(0)) throw new InvalidOperationException("Another tuning operation is active.");
        }
        catch (AbandonedMutexException)
        {
            mutex.ReleaseMutex();
            throw new InvalidOperationException("Interrupted CPU operation. Check the current table first.");
        }
        try
        {
            using var device = new PawnIntelSession();
            if (device.Open() is string reason) throw new InvalidOperationException("PawnIO: " + reason);
            work(device);
        }
        finally { mutex.ReleaseMutex(); }
    }

    internal static void RequirePerformance() => RequireProfile(RatioProfile.Performance, checkTemperature: true);

    internal static void RequireProfile(RatioProfile profile, bool checkTemperature)
    {
        // These paths can only lower a table already owned by this session. They
        // must still work when the Acer pipe goes away or the charger is removed.
        if (profile is RatioProfile.Exit or RatioProfile.Battery) return;
        if (profile == RatioProfile.Stop)
        {
            if (McpPowerSource.Read().IsAcConnected != true) throw new InvalidOperationException("AC power required.");
            return;
        }
        string client = CpuTunerGuard.Check();
        if (client != CpuTunerGuard.Clear) throw new InvalidOperationException("Tuner check: " + client);
        foreach (string name in new[] { "PredatorSense", "PSAgent" })
        {
            var processes = Process.GetProcessesByName(name);
            foreach (var process in processes) process.Dispose();
            if (processes.Length != 0) throw new InvalidOperationException("Close " + name + " first.");
        }
        var pipe = new AcerPipeSensorSource();
        // Allow a lower limit under load. Guard raises and the one-shot trial.
        if (checkTemperature)
        {
            int? temperature = pipe.ReadCpuTemperature();
            if (temperature is null or <= 0 or >= 90)
                throw new InvalidOperationException("Wait for CPU below 90 C. Reading: " + (temperature?.ToString() ?? "unavailable"));
        }
        if (!pipe.TryGetPowerMode(out byte mode, out string status) ||
            (profile, mode) is not ((RatioProfile.Performance, 4) or (RatioProfile.Turbo, 5) or
                (RatioProfile.OtherAc, 0 or 1 or 6)))
            throw new InvalidOperationException("Acer mode changed. " + status);
        if (McpPowerSource.Read().IsAcConnected != true) throw new InvalidOperationException("AC power required.");
    }
}

// Evidence only. Never reconstruct permission or restore data from a file.
internal sealed class TurboRatioJournal(string directory)
{
    private readonly string _path = Path.Combine(directory, "ratio-recovery.json");
    private bool _owned;
    internal bool Exists => File.Exists(_path);

    internal void Record(bool active) => Save(active
        ? new(RatioRecord.Turbo, RatioRecord.Turbo, RatioRecord.Performance) : null);

    internal void Save(RatioRecord? state)
    {
        if (state == null)
        {
            if (_owned) File.Delete(_path);
            _owned = false;
            return;
        }
        Directory.CreateDirectory(directory);
        string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, new
                {
                    timestamp = DateTimeOffset.Now,
                    table = "MSR_TURBO_RATIO_LIMIT",
                    original = TurboRatioChange.Format(state.Baseline),
                    last = TurboRatioChange.Format(state.Last),
                    requested = state.Pending is ulong next ? TurboRatioChange.Format(next) : null
                });
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, _path, overwrite: _owned);
            _owned = true;
        }
        finally { File.Delete(temp); }
    }
}
