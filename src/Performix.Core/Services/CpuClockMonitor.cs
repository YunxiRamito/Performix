using System;
using System.Runtime.InteropServices;
using PreySense.Core.Hardware;

namespace PreySense.Core.Services;

/// <summary>
/// Driverless CPU current frequency monitor.
/// Primary: Windows PDH counter <c>\Processor Information(_Total)\% Processor Performance</c>
/// scaled against the CPU's nominal base frequency (reflects Intel Turbo Boost above 100%).
/// Fallback: <c>powrprof.dll</c> <c>CallNtPowerInformation(ProcessorInformation)</c> reading
/// <c>CurrentMhz</c> across logical processors.
/// </summary>
public static class CpuClockMonitor
{
    private const int MinPlausibleMhz = 200;
    private const int MaxPlausibleMhz = 9000;
    private const string PdhPerformanceCounterPath = @"\Processor Information(_Total)\% Processor Performance";
    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhFmtNoCap100 = 0x00008000;
    private const uint PdhCStatusValidData = 0x00000000;
    private const uint PdhCStatusNewData = 0x00000001;
    private const uint PdhInvalidHandle = 0xC0000BBC;
    private const int ProcessorInformationLevel = 11;
    private const long PdhRetryBackoffMs = 30_000;

    private static readonly object SyncLock = new();
    private static readonly PROCESSOR_POWER_INFORMATION[] PowerInfoBuffer =
        new PROCESSOR_POWER_INFORMATION[Math.Max(1, Environment.ProcessorCount)];
    private static readonly uint PowerInfoBufferSize =
        (uint)(Marshal.SizeOf<PROCESSOR_POWER_INFORMATION>() * PowerInfoBuffer.Length);

    private static IntPtr _queryHandle;
    private static IntPtr _counterHandle;
    private static bool _primed;
    private static long _pdhBackoffUntilTick;
    private static double? _cachedBaseMhz;

    static CpuClockMonitor()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => ClosePdhQuery();
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct PDH_FMT_COUNTERVALUE
    {
        [FieldOffset(0)]
        public uint CStatus;

        [FieldOffset(8)]
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESSOR_POWER_INFORMATION
    {
        public uint Number;
        public uint MaxMhz;
        public uint CurrentMhz;
        public uint MhzLimit;
        public uint MaxIdleState;
        public uint CurrentIdleState;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQuery(string? szDataSource, IntPtr dwUserData, out IntPtr phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounter(
        IntPtr hQuery,
        string szFullCounterPath,
        IntPtr dwUserData,
        out IntPtr phCounter);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddCounter(
        IntPtr hQuery,
        string szFullCounterPath,
        IntPtr dwUserData,
        out IntPtr phCounter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr hQuery);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(
        IntPtr hCounter,
        uint dwFormat,
        out uint lpdwType,
        out PDH_FMT_COUNTERVALUE pValue);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr hQuery);

    [DllImport("powrprof.dll")]
    private static extern int CallNtPowerInformation(
        int informationLevel,
        IntPtr inputBuffer,
        uint inputBufferLength,
        [Out] PROCESSOR_POWER_INFORMATION[] outputBuffer,
        uint outputBufferLength);

    /// <summary>
    /// Reads the current CPU frequency in MHz without requiring a kernel driver,
    /// or returns <c>null</c> if no plausible frequency can be obtained.
    /// </summary>
    public static int? ReadCurrentFrequencyMhz() => ReadClockSnapshot().PerformanceMhz;

    /// <summary>Only the performance counter measures active frequency. The power
    /// information fallback may report nominal MHz even while turbo is active.</summary>
    public static CpuClockSnapshot ReadClockSnapshot()
    {
        lock (SyncLock)
        {
            int? pdhMhz = TryReadPdhFrequencyMhzLocked();
            return CreateSnapshot(pdhMhz, pdhMhz.HasValue ? null : TryReadPowerInfoCurrentMhzLocked());
        }
    }

    internal static CpuClockSnapshot CreateSnapshot(int? pdhMhz, int? powerInfoMhz) =>
        new(PerformanceMhz: pdhMhz ?? powerInfoMhz, EfficiencyMhz: null,
            ActiveMhz: pdhMhz, EffectiveMhz: null);

    private static int? TryReadPdhFrequencyMhzLocked()
    {
        try
        {
            if (Environment.TickCount64 < _pdhBackoffUntilTick)
                return null;

            if (_queryHandle == IntPtr.Zero)
            {
                if (PdhOpenQuery(null, IntPtr.Zero, out IntPtr query) != 0 || query == IntPtr.Zero)
                {
                    _pdhBackoffUntilTick = Environment.TickCount64 + PdhRetryBackoffMs;
                    return null;
                }

                uint addRc = PdhAddEnglishCounter(query, PdhPerformanceCounterPath, IntPtr.Zero, out IntPtr counter);
                if (addRc != 0)
                    addRc = PdhAddCounter(query, PdhPerformanceCounterPath, IntPtr.Zero, out counter);

                if (addRc != 0 || counter == IntPtr.Zero || PdhCollectQueryData(query) != 0)
                {
                    PdhCloseQuery(query);
                    _pdhBackoffUntilTick = Environment.TickCount64 + PdhRetryBackoffMs;
                    return null;
                }

                _queryHandle = query;
                _counterHandle = counter;
                _primed = true;
                // First sample only primes the rate counter; a second sample is required for a delta.
                return null;
            }

            if (!_primed)
            {
                if (PdhCollectQueryData(_queryHandle) == 0)
                    _primed = true;
                return null;
            }

            if (PdhCollectQueryData(_queryHandle) != 0)
            {
                ClosePdhQueryLocked();
                _pdhBackoffUntilTick = Environment.TickCount64 + PdhRetryBackoffMs;
                return null;
            }

            uint fmtRc = PdhGetFormattedCounterValue(_counterHandle, PdhFmtDouble | PdhFmtNoCap100,
                out _, out PDH_FMT_COUNTERVALUE value);
            if (fmtRc == PdhInvalidHandle)
            {
                ClosePdhQueryLocked();
                _pdhBackoffUntilTick = Environment.TickCount64 + PdhRetryBackoffMs;
                return null;
            }

            if (fmtRc != 0
                || (value.CStatus != PdhCStatusValidData && value.CStatus != PdhCStatusNewData)
                || !double.IsFinite(value.DoubleValue)
                || value.DoubleValue <= 0)
            {
                return null;
            }

            double? baseMhz = GetNominalBaseMhzLocked();
            if (!baseMhz.HasValue)
                return null;

            int mhz = (int)Math.Round(baseMhz.Value * (value.DoubleValue / 100.0));
            return IsPlausibleMhz(mhz) ? mhz : null;
        }
        catch
        {
            ClosePdhQueryLocked();
            _pdhBackoffUntilTick = Environment.TickCount64 + PdhRetryBackoffMs;
            return null;
        }
    }

    private static double? GetNominalBaseMhzLocked()
    {
        if (_cachedBaseMhz is double cached && IsPlausibleDoubleMhz(cached))
            return cached;

        try
        {
            double? discovered = CpuTelemetryReader.DiscoverReferenceClockMhz(null);
            if (discovered is double cpuidMhz && IsPlausibleDoubleMhz(cpuidMhz))
            {
                _cachedBaseMhz = cpuidMhz;
                return cpuidMhz;
            }
        }
        catch
        {
            // Fall through to CallNtPowerInformation MaxMhz.
        }

        int? maxMhz = TryReadPowerInfoMaxMhzLocked();
        if (maxMhz.HasValue)
        {
            _cachedBaseMhz = maxMhz.Value;
            return maxMhz.Value;
        }

        return null;
    }

    private static int? TryReadPowerInfoCurrentMhzLocked()
    {
        try
        {
            if (CallNtPowerInformation(ProcessorInformationLevel, IntPtr.Zero, 0, PowerInfoBuffer, PowerInfoBufferSize) != 0)
                return null;

            uint best = 0;
            for (int i = 0; i < PowerInfoBuffer.Length; i++)
            {
                uint current = PowerInfoBuffer[i].CurrentMhz;
                if (current is >= MinPlausibleMhz and <= MaxPlausibleMhz && current > best)
                    best = current;
            }

            return best > 0 ? (int)best : null;
        }
        catch
        {
            return null;
        }
    }

    private static int? TryReadPowerInfoMaxMhzLocked()
    {
        try
        {
            if (CallNtPowerInformation(ProcessorInformationLevel, IntPtr.Zero, 0, PowerInfoBuffer, PowerInfoBufferSize) != 0)
                return null;

            uint best = 0;
            for (int i = 0; i < PowerInfoBuffer.Length; i++)
            {
                uint max = PowerInfoBuffer[i].MaxMhz;
                if (max is >= MinPlausibleMhz and <= MaxPlausibleMhz && max > best)
                    best = max;
            }

            return best > 0 ? (int)best : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsPlausibleMhz(int mhz) => mhz is >= MinPlausibleMhz and <= MaxPlausibleMhz;

    private static bool IsPlausibleDoubleMhz(double mhz) =>
        double.IsFinite(mhz) && mhz is >= MinPlausibleMhz and <= MaxPlausibleMhz;

    private static void ClosePdhQuery()
    {
        lock (SyncLock)
            ClosePdhQueryLocked();
    }

    private static void ClosePdhQueryLocked()
    {
        if (_queryHandle != IntPtr.Zero)
        {
            try { PdhCloseQuery(_queryHandle); } catch { }
            _queryHandle = IntPtr.Zero;
            _counterHandle = IntPtr.Zero;
            _primed = false;
        }
    }
}
