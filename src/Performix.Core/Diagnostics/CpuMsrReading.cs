using System.Diagnostics;

namespace PreySense.Core.Diagnostics;

/// <summary>
/// Current IA flags apply only to the logical processor sampled at the instant of the read.
/// Null means unknown. Reported package power may be biased by firmware current reporting.
/// </summary>
public sealed record CpuMsrReading
{
    public string Status { get; init; } = "unavailable";
    public int[] TurboRatios { get; init; } = [];
    public double? Pl1Watts { get; init; }
    public double? Pl2Watts { get; init; }
    public double? PackageWatts { get; init; }
    public bool? Edp { get; init; }
    public bool? MaxTurbo { get; init; }
    public bool? Pl1 { get; init; }
    public bool? Pl2 { get; init; }
    public bool? Thermal { get; init; }
    public bool? Prochot { get; init; }
    public bool? RingEdp { get; init; }
    public string? VrRaw { get; init; }
}

internal sealed class CpuMsrDecoder
{
    private (uint Energy, int Exponent, long Timestamp)? _previous;

    internal CpuMsrReading Decode(ulong? turbo, ulong? vr, ulong? limits, ulong? units,
        ulong? ia, ulong? ring, ulong? energy, long timestamp)
    {
        if (ia == ulong.MaxValue) ia = null;
        if (ring == ulong.MaxValue) ring = null;
        if (vr == ulong.MaxValue) vr = null;
        if (limits == ulong.MaxValue) limits = null;
        if (units is 0 or ulong.MaxValue) units = null;
        if (energy > uint.MaxValue) energy = null;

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
            && ia.HasValue && ring.HasValue && energy.HasValue;
        var empty = ratios.Length == 0 && vr is null && limits is null && units is null
            && ia is null && ring is null && energy is null;

        return new CpuMsrReading
        {
            Status = complete ? "ok" : empty ? "unavailable" : "partial",
            TurboRatios = ratios,
            VrRaw = vr is null ? null : $"0x{vr:X16}",
            Pl1Watts = Limit(limits, units),
            Pl2Watts = Limit(limits >> 32, units),
            PackageWatts = PackagePower(energy, units, timestamp),
            // Intel SDM Vol. 4, MSR_CORE_PERF_LIMIT_REASONS / MSR_RING_PERF_LIMIT_REASONS.
            // Only the live bits count. Sticky log bits 16..31 may predate this session.
            Prochot = Bit(ia, 0),
            Thermal = Bit(ia, 1),
            Edp = Bit(ia, 8),
            Pl1 = Bit(ia, 10),
            Pl2 = Bit(ia, 11),
            MaxTurbo = Bit(ia, 12),
            RingEdp = Bit(ring, 8)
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
