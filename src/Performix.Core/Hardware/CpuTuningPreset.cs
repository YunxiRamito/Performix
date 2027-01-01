namespace PreySense.Core.Hardware;

/// <summary>PH317-55 settings, in watts, ratio and signed millivolts.</summary>
public sealed record CpuTuningPreset(int Pl1Watts = 115, int Pl2Watts = 115, int Ratio = 46,
    double CoreMv = -70.3125, double CacheMv = -70.3125, double GpuMv = -35.15625)
{
    public const double StepMv = 1000d / 1024;
    public static string Key(byte mode) => mode switch
    {
        4 => "Performance", 5 => "Turbo", _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    private static bool ValidOffset(double mv) =>
        mv is >= -81 * StepMv and <= 0 && mv % StepMv == 0;

    public bool IsValid() => Pl1Watts >= 15 && Pl2Watts <= 115 && Pl1Watts <= Pl2Watts &&
        Ratio is >= 25 and <= 46 && ValidOffset(CoreMv) && ValidOffset(CacheMv) && ValidOffset(GpuMv);

    // Bridge snapshots contain eight active-core limits, not a sampled clock speed.
    internal bool? MatchesRatios(string[] ratios)
    {
        if (ratios.Length != 8) return null;
        bool match = true;
        foreach (var value in ratios)
        {
            if (!int.TryParse(value, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out int ratio)) return null;
            match &= ratio == Ratio;
        }
        return match;
    }

    public int[] ToArguments()
    {
        if (!IsValid()) throw new ArgumentOutOfRangeException(nameof(CpuTuningPreset));
        return [Pl1Watts, Pl2Watts, Ratio, (int)(CoreMv / StepMv), (int)(CacheMv / StepMv), (int)(GpuMv / StepMv)];
    }
}

// Live state is never reconstructed from a file. Pending covers both sides of
// a lost reply (including a partial write during a move between two presets).
internal sealed record CpuRecovery(string Original, string Last, string? Pending = null)
{
    public bool HasChanges => Original != Last || (Pending != null && Original != Pending);
    public string[] Arguments => Pending == null ? [Original, Last] : [Original, Last, Pending];
}

/// <summary>Serialized by the host. Only a verified write arms an automatic mode.</summary>
internal sealed class CpuTuningSession(
    Func<byte, CpuTuningPreset, Action<string, string>, Task<string>> apply,
    Func<CpuRecovery, Task<string>> restore,
    Action<CpuRecovery?>? checkpoint = null)
{
    private readonly Dictionary<byte, CpuTuningPreset> _armed = [];
    private CpuRecovery? _recovery;
    public byte? Active { get; private set; }
    public bool Armed(byte mode) => _armed.ContainsKey(mode);
    public bool CanStop(byte mode) => Active == mode || Armed(mode);
    public bool IsApplied(byte mode, CpuTuningPreset preset) =>
        Active == mode && _armed.TryGetValue(mode, out var applied) && applied == preset;

    // Saving a replacement is not permission to apply or restore anything. Retire
    // the old automatic preset, keeping Active and its baseline for a later restore.
    public void PresetSaved(byte mode, CpuTuningPreset preset)
    {
        if (_armed.TryGetValue(mode, out var previous) && previous != preset)
            _armed.Remove(mode);
    }

    public bool HasWork => _armed.Count > 0 || _recovery != null;
    public bool NeedsRecovery { get; private set; }
    public string Skipped { get; private set; } = "";

    public async Task EnableAsync(byte mode, CpuTuningPreset preset)
    {
        _ = CpuTuningPreset.Key(mode);
        if (!preset.IsValid()) throw new ArgumentOutOfRangeException(nameof(preset));
        if (NeedsRecovery) throw new InvalidOperationException("Check and restore the previous CPU changes first.");
        bool prepared = false;
        void Prepare(string before, string target)
        {
            if (prepared) throw new InvalidDataException("Duplicate XTU proposal.");
            VerifyCurrent(before);
            var pending = new CpuRecovery(_recovery?.Original ?? before, before, target);
            if (pending.HasChanges) checkpoint?.Invoke(pending);
            _recovery = pending;
            prepared = true;
        }

        try
        {
            var actual = await apply(mode, preset, Prepare);
            if (!prepared || _recovery?.Pending != actual)
                throw new InvalidDataException("XTU did not verify the proposed settings.");
            _recovery = new(_recovery.Original, actual);
        }
        catch
        {
            if (prepared) RequireRecovery();
            throw;
        }
        Skipped = "";
        Active = mode;
        _armed[mode] = preset;
    }

    public void VerifyCurrent(string actual)
    {
        if (_recovery == null || NeedsRecovery || _recovery.Last == actual) return;
        RequireRecovery();
        throw new InvalidOperationException("CPU settings changed outside Performix. Automatic tuning paused.");
    }

    private void RequireRecovery()
    {
        _armed.Clear();
        Active = null;
        NeedsRecovery = _recovery != null;
    }

    public async Task ReconcileAsync(byte? confirmedAcMode)
    {
        if (NeedsRecovery || confirmedAcMode == Active) return;
        if (confirmedAcMode is byte mode && _armed.TryGetValue(mode, out var preset))
        {
            try { await EnableAsync(mode, preset); }
            catch
            {
                _armed.Remove(mode);
                await RestoreAsync();
                throw;
            }
        }
        else await RestoreAsync();
    }

    public async Task DisableAsync(byte mode)
    {
        if (Active == mode || NeedsRecovery) await RestoreAsync();
        _armed.Remove(mode);
    }

    public async Task RestoreAsync()
    {
        if (_recovery == null) return;
        try
        {
            Skipped = _recovery.HasChanges ? await restore(_recovery) : "";
            checkpoint?.Invoke(null);
            if (Skipped.Length > 0) _armed.Clear();
            _recovery = null;
            NeedsRecovery = false;
            Active = null;
        }
        catch
        {
            RequireRecovery();
            throw;
        }
    }
}
