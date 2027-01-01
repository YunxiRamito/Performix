namespace PreySense.Core.Hardware;

// Deliberately no generic register API, no user-supplied values, and no XTU snapshots.
internal interface ITurboTable
{
    ulong ReadTable();
    bool CanProgram();
    void Replace(ulong expected, ulong desired);
}

// A native precondition failed before a write was issued. Do not "restore" an
// identical-looking table that another controller selected in that interval.
internal sealed class TurboWriteNotStarted(string message) : InvalidOperationException(message);

internal sealed class TurboRatioChange(Action<bool> journal)
{
    internal const ulong Original = 0x2E2E2E2E2E2E2E2EUL;
    internal const ulong Reduced = 0x2C2C2C2C2C2C2C2CUL;
    internal bool Pending { get; private set; }

    internal static string Format(ulong table) =>
        string.Join("/", Enumerable.Range(0, 8).Select(i => (table >> (8 * i)) & 255));

    internal void Begin(ITurboTable device, Action guard, Action settle)
    {
        if (Pending) throw new InvalidOperationException("Restore the previous ratio change first.");
        guard();
        if (!device.CanProgram()) throw new InvalidOperationException("CPU reports read-only turbo ratios.");
        if (device.ReadTable() != Original) throw new InvalidOperationException("Expected eight 46x limits.");
        journal(true);
        bool issued = false;
        try
        {
            guard();
            if (device.ReadTable() != Original) throw new InvalidOperationException("Baseline changed.");
            Pending = issued = true;
            try { device.Replace(Original, Reduced); }
            catch (TurboWriteNotStarted) { Pending = issued = false; throw; }
            VerifyTarget(device);
            settle();
            VerifyTarget(device);
        }
        catch
        {
            if (!issued) journal(false);
            throw;
        }
    }

    private static void VerifyTarget(ITurboTable device)
    {
        ulong observed = device.ReadTable();
        if (observed != Reduced)
            throw new InvalidOperationException("44x readback mismatch: " + Format(observed));
    }

    internal void Restore(ITurboTable device)
    {
        if (!Pending) return;
        ulong observed = device.ReadTable();
        if (observed == Reduced)
        {
            device.Replace(Reduced, Original);
            observed = device.ReadTable();
        }
        if (observed != Original)
            throw new InvalidOperationException("Original ratios not confirmed. Preserved table: " + Format(observed));
        journal(false);
        Pending = false;
    }

}

internal sealed class TurboRatioTrial(ITurboTable device, Action guard, Action<bool> journal, Action settle)
{
    internal void Run()
    {
        var change = new TurboRatioChange(journal);
        try { change.Begin(device, guard, settle); }
        finally { change.Restore(device); }
    }
}
