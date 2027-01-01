namespace PreySense.Core.Hardware;

internal enum RatioProfile { Performance, Turbo, OtherAc, Battery, Exit, Stop }

// Acer events can precede or miss a Windows AC transition. Only retry power
// detection, never an unverified write. A known unplug is handled immediately.
internal sealed class RatioSupplyWatch
{
    private int _checks;
    internal bool OnAc { get; private set; } = true;

    internal bool ShouldCheck(bool? ac)
    {
        if (ac == null) return false;
        if (ac == OnAc) { _checks = 0; return false; }
        if (_checks >= 3) return false;
        _checks++;
        return true;
    }

    internal void Confirm(bool ac)
    {
        OnAc = ac;
        _checks = 0;
    }
}

internal sealed record RatioRecord(ulong Baseline, ulong Last, ulong? Pending = null)
{
    internal const ulong Low = 0x2A2A2A2A2A2A2A2AUL;
    internal const ulong Performance = TurboRatioChange.Reduced;
    internal const ulong Turbo = TurboRatioChange.Original;
    internal static bool Known(ulong value) => value is Low or Performance or Turbo;
    internal static bool Allowed(ulong from, ulong to) => from != to && Known(from) && Known(to);

    internal ulong Target(RatioProfile profile) => profile switch
    {
        RatioProfile.Battery or RatioProfile.Exit => Low,
        RatioProfile.Performance => Performance,
        RatioProfile.Turbo => Turbo,
        RatioProfile.OtherAc or RatioProfile.Stop => Baseline,
        _ => throw new ArgumentOutOfRangeException(nameof(profile))
    };
}

// Serialized with the XTU session. Only explicit activation grants ownership.
// Reopening the program never replays a record or takes ownership of an existing 42x.
internal sealed class PerformanceRatioSession(
    Action<Action<ITurboTable>> exclusive, Action<RatioProfile, bool> guard,
    Action<RatioRecord?> journal, Action settle)
{
    private RatioRecord? _owned;
    private bool _finishAt42;
    internal bool Armed { get; private set; }
    internal int? ActiveRatio => Armed && _owned is { Pending: null } owned ? (int)(owned.Last & 255) : null;
    internal bool Active => ActiveRatio == 44;
    internal bool NeedsRecovery => !Armed && _owned is not null;
    internal bool HasWork => _owned is not null;
    internal bool ExternalChange { get; private set; }

    internal void Enable()
    {
        if (HasWork) throw new InvalidOperationException("Ratio session already active or awaiting recovery.");
        ExternalChange = _finishAt42 = false;
        exclusive(device =>
        {
            if (!device.CanProgram()) throw new InvalidOperationException("CPU reports read-only turbo ratios.");
            var start = device.ReadTable();
            if (start is not (RatioRecord.Low or RatioRecord.Turbo))
                throw new InvalidOperationException("Expected eight 42x or eight 46x limits.");
            try
            {
                Change(device, new(start, start), RatioProfile.Performance);
                Armed = true;
            }
            catch
            {
                Armed = false;
                if (_owned != null) Finish(device, RatioProfile.Stop);
                throw;
            }
        });
    }

    internal void Reconcile(RatioProfile profile)
    {
        if (!Armed) return;
        if (profile is RatioProfile.Exit or RatioProfile.Stop) throw new ArgumentOutOfRangeException(nameof(profile));
        try
        {
            exclusive(device =>
            {
                if (!Owns(device.ReadTable())) return;
                var state = _owned!;
                if (state.Last == state.Target(profile)) return;
                // An unsuccessful mode switch pauses follow-up increases. The
                // initial table may also be our current Turbo table. Retain it
                // so unplugging and quitting can still apply the lower cap.
                Change(device, state, profile);
            });
        }
        catch
        {
            Armed = false;
            if (profile == RatioProfile.Battery) _finishAt42 = true;
            throw;
        }
    }

    internal void Disable() => FinishSession(RatioProfile.Stop);
    internal void Exit() => FinishSession(RatioProfile.Exit);
    internal void OnBattery()
    {
        if (Armed) Reconcile(RatioProfile.Battery);
        else if (NeedsRecovery) Exit();
    }

    private void FinishSession(RatioProfile profile)
    {
        if (_owned == null) return;
        Armed = false;
        _finishAt42 |= profile == RatioProfile.Exit;
        exclusive(device => Finish(device, _finishAt42 ? RatioProfile.Exit : profile));
    }

    private void Finish(ITurboTable device, RatioProfile profile)
    {
        var table = device.ReadTable();
        if (!Owns(table)) return;
        var state = _owned! with { Last = table, Pending = null };
        if (table != state.Target(profile)) Change(device, state, profile);
        Release();
    }

    private void Change(ITurboTable device, RatioRecord state, RatioProfile profile)
    {
        var target = state.Target(profile);
        if (!RatioRecord.Allowed(state.Last, target))
            throw new InvalidOperationException("Unsupported ratio transition.");
        bool increasing = target > state.Last;
        guard(profile, increasing);
        var pending = state with { Pending = target };
        journal(pending);
        _owned = state;
        guard(profile, increasing);
        if (!Owns(device.ReadTable())) throw new InvalidOperationException("Baseline changed.");
        _owned = pending;
        try { device.Replace(state.Last, target); }
        catch (TurboWriteNotStarted)
        {
            _owned = state;
            if (device.ReadTable() != state.Last) Release(external: true);
            throw;
        }
        RequireTarget(device, target);
        settle();
        RequireTarget(device, target);
        var confirmed = state with { Last = target, Pending = null };
        _owned = confirmed;
        journal(confirmed);
    }

    private static void RequireTarget(ITurboTable device, ulong target)
    {
        ulong read = device.ReadTable();
        if (read != target) throw new InvalidOperationException("Ratio readback mismatch: " + TurboRatioChange.Format(read));
    }

    // This method never writes. A third table is evidence of an external change,
    // even when it equals a former baseline or a different known preset.
    internal void Verify(ulong observed)
    {
        if (!Armed) return;
        try { Owns(observed); }
        catch { Armed = false; throw; }
    }

    private bool Owns(ulong observed)
    {
        if (_owned == null) return false;
        if (observed == _owned.Last || observed == _owned.Pending) return true;
        for (int i = 0; i < 8; i++)
            if (((observed >> (8 * i)) & 255) is 0 or 255)
                throw new InvalidOperationException("Incomplete hardware ratio table.");
        Release(external: true);
        return false;
    }

    private void Release(bool external = false)
    {
        Armed = false;
        ExternalChange |= external;
        // If another controller took over, even failed journal cleanup must
        // never let a later retry claim its settings.
        if (external) _owned = null;
        journal(null);
        _owned = null;
    }
}
