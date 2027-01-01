using System.Diagnostics;

namespace PreySense.Core.Diagnostics;

/// <summary>
/// IA and Ring reasons are package-scoped on Tiger Lake. CurrentLimit and CrossDomain
/// describe the sampled core. SampledProcessor is the logical CPU observed around that read.
/// Null means unknown. Reported package power may be biased by firmware current reporting.
/// </summary>
public sealed record CpuMsrReading
{
    public CpuActivity? Activity { get; init; }
    public string Status { get; init; } = "unavailable";
    public int[] TurboRatios { get; init; } = [];
    internal ulong? RawTurboTable()
    {
        if (TurboRatios.Length != 8) return null;
        ulong table = 0;
        for (int i = 0; i < 8; i++)
        {
            if (TurboRatios[i] is < 1 or > 254) return null;
            table |= (ulong)TurboRatios[i] << (8 * i);
        }
        return table;
    }

    // Compare two independently sampled tables. An absent value cannot confirm a match.
    internal bool? MatchesXtuRatios(string[] xtu)
    {
        if (TurboRatios.Length != 8 || xtu.Length != 8) return null;
        bool equal = true;
        for (int i = 0; i < 8; i++)
        {
            if (!int.TryParse(xtu[i], System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var ratio) ||
                ratio is < 1 or >= 255 || TurboRatios[i] is < 1 or >= 255) return null;
            equal &= ratio == TurboRatios[i];
        }
        return equal;
    }
    public double? Pl1Watts { get; init; }
    public double? Pl2Watts { get; init; }
    public double? PackageWatts { get; init; }
    public bool? Edp { get; init; }
    /// <summary>Sticky IA Other log bit. It remains set after a prior event until firmware clears it.</summary>
    public bool? EdpLog { get; init; }
    public bool? MaxTurbo { get; init; }
    public bool? Pl1 { get; init; }
    public bool? Pl2 { get; init; }
    public bool? Thermal { get; init; }
    public bool? Prochot { get; init; }
    public bool? RingEdp { get; init; }
    /// <summary>Sticky Ring Other log bit. It remains set after a prior event until firmware clears it.</summary>
    public bool? RingEdpLog { get; init; }
    public bool? VrThermal { get; init; }
    public bool? VrTdc { get; init; }
    public bool? RingVrThermal { get; init; }
    public bool? RingVrTdc { get; init; }
    public bool? Ratl { get; init; }
    public bool? VrConfigLocked { get; init; }
    public bool? CurrentLimit { get; init; }
    public bool? CrossDomain { get; init; }
    public int? SampledProcessor { get; init; }
    public string? VrRaw { get; init; }
}

internal sealed class CpuMsrDecoder
{
    private (uint Energy, int Exponent, long Timestamp)? _previous;

    internal CpuMsrReading Decode(ulong? turbo, ulong? vr, ulong? limits, ulong? units,
        ulong? ia, ulong? ring, ulong? energy, long timestamp,
        ulong? coreTherm = null, int? before = null, int? after = null, bool expectCoreTherm = false)
    {
        if (ia == ulong.MaxValue) ia = null;
        if (ring == ulong.MaxValue) ring = null;
        if (vr == ulong.MaxValue) vr = null;
        if (limits == ulong.MaxValue) limits = null;
        if (units is 0 or ulong.MaxValue) units = null;
        if (energy > uint.MaxValue) energy = null;
        // IA32_THERM_STATUS[31] is the DTS reading-valid flag. Conservatively discard
        // the optional core sample if the sensor lacks a valid reading on this SKU.
        if (coreTherm is >= uint.MaxValue || Bit(coreTherm, 31) != true) coreTherm = null;

        int[] ratios = [];
        if (turbo is ulong raw && raw != 0 && raw != ulong.MaxValue)
        {
            ratios = new int[8];
            for (var i = 0; i < ratios.Length; i++)
            {
                ratios[i] = (int)((raw >> (i * 8)) & 0xff);
                if (ratios[i] is 0 or 255)
                {
                    ratios = [];
                    break;
                }
            }
        }

        var complete = ratios.Length == 8 && vr.HasValue && limits.HasValue && units.HasValue
            && ia.HasValue && ring.HasValue && energy.HasValue && (!expectCoreTherm || coreTherm.HasValue);
        var empty = ratios.Length == 0 && vr is null && limits is null && units is null
            && ia is null && ring is null && energy is null && coreTherm is null;

        return new CpuMsrReading
        {
            Status = complete ? "ok" : empty ? "unavailable" : "partial",
            TurboRatios = ratios,
            VrRaw = vr is null ? null : $"0x{vr:X16}",
            VrConfigLocked = Bit(vr, 31), // MSR_VR_CURRENT_CONFIG lock, independent of OC lock.
            Pl1Watts = Limit(limits, units),
            Pl2Watts = Limit(limits >> 32, units),
            PackageWatts = PackagePower(energy, units, timestamp),
            // Intel SDM Vol. 4, MSR_CORE_PERF_LIMIT_REASONS / MSR_RING_PERF_LIMIT_REASONS.
            // Only the live bits count. Sticky log bits 16..31 may predate this session.
            Prochot = Bit(ia, 0),
            Thermal = Bit(ia, 1),
            Ratl = Bit(ia, 5),
            VrThermal = Bit(ia, 6),
            VrTdc = Bit(ia, 7),
            Edp = Bit(ia, 8), // Other: electrical or other constraints.
            EdpLog = Bit(ia, 24), // Other log: sticky history, not a live limiter.
            Pl1 = Bit(ia, 10),
            Pl2 = Bit(ia, 11), // Combined PL2/PL3 indication.
            MaxTurbo = Bit(ia, 12),
            RingVrThermal = Bit(ring, 6),
            RingVrTdc = Bit(ring, 7),
            RingEdp = Bit(ring, 8), // Other, as for IA.
            RingEdpLog = Bit(ring, 24), // Other log: sticky history, not a live limiter.
            CurrentLimit = Bit(coreTherm, 12),
            CrossDomain = Bit(coreTherm, 14),
            SampledProcessor = coreTherm.HasValue && before == after ? before : null
        };
    }

    private static bool? Bit(ulong? value, int bit) =>
        value is ulong raw ? (raw & (1UL << bit)) != 0 : null;

    private static double? Limit(ulong? word, ulong? units)
    {
        if (word is not ulong raw || units is not ulong scale || (raw & 0x8000) == 0)
            return null;
        return (raw & 0x7fff) / (double)(1 << (int)(scale & 0xf));
    }

    private double? PackagePower(ulong? energy, ulong? units, long timestamp)
    {
        var previous = _previous;
        _previous = null;
        if (energy is not ulong counter || units is not ulong scale)
            return null;

        var exponent = (int)((scale >> 8) & 0x1f);
        _previous = ((uint)counter, exponent, timestamp);
        if (previous is not { } last || last.Exponent != exponent)
            return null;

        var seconds = Stopwatch.GetElapsedTime(last.Timestamp, timestamp).TotalSeconds;
        if (seconds is < 0.05 or > 30)
            return null;

        // MSR_PKG_ENERGY_STATUS is a wrapping 32-bit counter. A reset usually produces
        // an implausibly large delta. Keep low non-zero readings even with an IMON offset.
        var delta = unchecked((uint)counter - last.Energy);
        var watts = Math.ScaleB((double)delta, -exponent) / seconds;
        return watts is > 0 and <= 500 ? watts : null;
    }
}
