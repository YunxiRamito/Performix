using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;

namespace PreySense.Core.Diagnostics;

/// Rates over one complete interval on the validated i9-11900H.
public sealed record CpuActivity(double BusyMhz, double EffectiveMhz, double C0Percent);

/// A single diagnostic session owns the two snapshots. No timer, process-wide
/// affinity, counter resets, or sampling outside the visible diagnostic panel.
internal sealed class CpuActivityCounters
{
    internal const int LogicalCount = 16;
    private const double ReferenceMhz = 2500;
    // Affinity switches can wait behind busy threads. Each CPU uses its own
    // time interval, but keep the sweep within 10% of the 2 s sampling period.
    private const double SweepBudgetMs = 200;
    private const double PairBudgetMs = 2.5;
    internal readonly record struct Point(long Tick, ulong Actual, ulong Reference);
    private Point[] _last = new Point[LogicalCount];
    private Point[] _next = new Point[LogicalCount];
    private bool _primed;
    private bool? _supported;

    // As in turbostat, use APERF / elapsed for the effective rate, and
    // nominal MHz * APERF / MPERF for the rate during active time. Normalize
    // each logical CPU by its own interval before aggregating the rates.
    internal static CpuActivity? Measure(ReadOnlySpan<Point> before, ReadOnlySpan<Point> after)
    {
        if (before.Length != LogicalCount || after.Length != LogicalCount) return null;
        double actual = 0, reference = 0;
        for (int i = 0; i < LogicalCount; i++)
        {
            var a = before[i];
            var b = after[i];
            if (b.Tick <= a.Tick || b.Actual <= a.Actual || b.Reference <= a.Reference) return null;
            double seconds = (b.Tick - a.Tick) / (double)Stopwatch.Frequency;
            if (seconds is < 0.35 or > 4.5) return null;
            double mhz = (b.Actual - a.Actual) / (seconds * 1e6);
            double refMhz = (b.Reference - a.Reference) / (seconds * 1e6);
            // Reject incoherent pairs, a suspended system, and implausible virtual counters.
            if (refMhz > ReferenceMhz * 1.02 || ReferenceMhz * mhz / refMhz is < 100 or > 5200)
                return null;
            actual += mhz;
            reference += refMhz;
        }
        if (reference < LogicalCount * ReferenceMhz * 0.01) return null;
        return new(ReferenceMhz * actual / reference, actual / LogicalCount,
            Math.Min(100, 100 * reference / (LogicalCount * ReferenceMhz)));
    }

    internal CpuActivity? Sample(Func<ulong, ulong?> read)
    {
        // Only the explicit diagnostic session uses a dedicated short-lived
        // worker. Do not change affinity on any caller's UI or thread-pool thread.
        if (Thread.CurrentThread.IsThreadPoolThread || _supported == false) return null;
        bool hadBaseline = _primed;
        _primed = false;
        try
        {
            _supported ??= X86Base.IsSupported && X86Base.CpuId(0, 0).Eax >= 6 &&
                (X86Base.CpuId(6, 0).Ecx & 1) != 0 && GetActiveProcessorCount(0) == LogicalCount &&
                ((read(0xCE) >> 8) & 255) == 25;
            if (_supported != true || !Capture(read)) return null;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or EntryPointNotFoundException
            or PlatformNotSupportedException or IOException)
        {
            _supported = false;
            return null;
        }
        var result = hadBaseline ? Measure(_last, _next) : null;
        (_last, _next) = (_next, _last);
        _primed = true;
        return result;
    }

    private bool Capture(Func<ulong, ulong?> read)
    {
        nint thread = GetCurrentThread();
        nuint previous = 0;
        long start = Stopwatch.GetTimestamp();
        try
        {
            for (int i = 0; i < LogicalCount; i++)
            {
                if (Stopwatch.GetElapsedTime(start).TotalMilliseconds > SweepBudgetMs) return false;
                nuint old = SetThreadAffinityMask(thread, (nuint)1 << i);
                if (old == 0) return false;
                if (i == 0)
                {
                    previous = old;
                    if (old != 0xffff) { _supported = false; return false; }
                }
                if (Stopwatch.GetElapsedTime(start).TotalMilliseconds > SweepBudgetMs) return false;
                if (!TryReadPair(read, Stopwatch.GetTimestamp, out _next[i]))
                {
                    return false;
                }
            }
        }
        finally
        {
            if (previous != 0 && SetThreadAffinityMask(thread, previous) == 0) _supported = false;
        }
        return _supported == true && Stopwatch.GetElapsedTime(start).TotalMilliseconds <= SweepBudgetMs;
    }

    internal static bool TryReadPair(Func<ulong, ulong?> read, Func<long> timestamp, out Point point)
    {
        point = default;
        // A preemption between APERF and MPERF can skew their ratio. Discard
        // both values and allow one fresh pair on the same logical processor.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            long first = timestamp();
            ulong? actual = read(0xE8), reference = read(0xE7);
            long end = timestamp();
            if (actual is null or 0 or ulong.MaxValue || reference is null or 0 or ulong.MaxValue)
                return false;
            if (end < first || Stopwatch.GetElapsedTime(first, end).TotalMilliseconds > PairBudgetMs) continue;
            point = new(first + (end - first) / 2, actual.Value, reference.Value);
            return true;
        }
        return false;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GetCurrentThread();
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nuint SetThreadAffinityMask(nint thread, nuint mask);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetActiveProcessorCount(ushort group);
}
