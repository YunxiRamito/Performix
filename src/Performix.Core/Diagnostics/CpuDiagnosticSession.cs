using System.Globalization;
using System.Text;

namespace PreySense.Core.Diagnostics;

/// Package-scoped IA/Ring readings and an adjacent sample of one core.
public sealed record CpuDiagnosticSample(DateTimeOffset Timestamp, CpuOsReading Os,
    CpuMsrReading Msr, CpuTunerStatus Tuners, bool PowerSuspect)
{
    public CpuVoltageTelemetry Voltage { get; init; } = new();
    public CpuXtuEvidence Xtu { get; init; } = new();
}

/// Owned by a visible diagnostic panel. There is no background sampler at startup.
public sealed class CpuDiagnosticSession : IDisposable
{
    internal const int Capacity = 120;
    private readonly object _gate = new();
    private readonly Queue<CpuDiagnosticSample> _history = new(Capacity);
    private readonly Func<CpuOsReading> _os;
    private readonly Func<CpuMsrReading> _msr;
    private readonly Func<CpuTunerStatus> _tuners;
    private readonly Action _close;
    private readonly TimeProvider _time;
    private readonly Lazy<CpuXtuEvidence>? _xtu;
    private readonly Func<CpuVoltageTelemetry>? _voltage;
    private CpuTunerStatus? _cachedTuners;
    private long _lastProbe;
    private int _lowPowerCount;
    private bool _sampling;
    private bool _disposed;

    public CpuDiagnosticSession()
    {
        // Creating readers may open PDH, verify a signature or acquire a device.
        // Even their constructors run off the UI thread.
        var os = new Lazy<CpuOsReader>(() => new CpuOsReader());
        var msr = new Lazy<CpuMsrReader>(() => new CpuMsrReader());
        _os = () => os.Value.Read();
        var counters = new CpuActivityCounters();
        _msr = () => msr.Value.Read(counters);
        _tuners = CpuTunerProbe.Inspect;
        _xtu = new(() => TryRead(CpuXtuEvidence.Inspect) ?? new());
        _voltage = CpuVoltageTelemetry.Read;
        _time = TimeProvider.System;
        _close = () =>
        {
            try { if (msr.IsValueCreated) msr.Value.Dispose(); }
            finally { if (os.IsValueCreated) os.Value.Dispose(); }
        };
    }

    internal CpuDiagnosticSession(Func<CpuOsReading> os, Func<CpuMsrReading> msr,
        Func<CpuTunerStatus> tuners, Action close, TimeProvider? time = null)
    {
        _os = os;
        _msr = msr;
        _tuners = tuners;
        _close = close;
        _time = time ?? TimeProvider.System;
    }

    public IReadOnlyList<CpuDiagnosticSample> History
    {
        get { lock (_gate) return _history.ToArray(); }
    }

    // A stopped recording holds no PDH query or device. Keep its exportable
    // history, but never average counters across the unobserved pause.
    public CpuDiagnosticSession Resume()
    {
        lock (_gate)
        {
            if (!_disposed || _sampling) throw new InvalidOperationException("Stop sampling before resuming.");
            var next = new CpuDiagnosticSession();
            foreach (var sample in _history) next._history.Enqueue(sample);
            return next;
        }
    }

    public static (int Hits, int Measured) HighLoadEdp(IReadOnlyList<CpuDiagnosticSample> samples) =>
        SummarizeEdp(samples).High;

    // Each denominator counts only readable samples. A sampled core and package
    // are read in sequence, so co-occurrence cannot establish the cause of EDP.
    public static ((int Hits, int Measured) High, (int Hits, int Measured) Lower,
        (int Hits, int Measured) CurrentDuringHighEdp) SummarizeEdp(IReadOnlyList<CpuDiagnosticSample> samples)
    {
        int high = 0, highHits = 0, lower = 0, lowerHits = 0, current = 0, currentHits = 0;
        foreach (var sample in samples)
        {
            if (sample.Os.BusyPercent is not (>= 0 and <= 100) || sample.Msr.Edp is not bool edp)
                continue;
            if (sample.Os.BusyPercent < 90)
            {
                lower++;
                if (edp) lowerHits++;
                continue;
            }
            high++;
            if (!edp) continue;
            highHits++;
            if (sample.Msr.CurrentLimit is bool limited)
            {
                current++;
                if (limited) currentHits++;
            }
        }
        return ((highHits, high), (lowerHits, lower), (currentHits, current));
    }

    public async Task<CpuDiagnosticSample> SampleAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_sampling) throw new InvalidOperationException("A CPU sample is already in progress.");
            _sampling = true;
        }
        try
        {
            // Isolate temporary per-CPU affinity from the UI and shared worker pool.
            return await Task.Factory.StartNew(() => Collect(cancellationToken), cancellationToken,
                TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default)
                .ConfigureAwait(false);
        }
        finally
        {
            bool close;
            lock (_gate) { _sampling = false; close = _disposed; }
            if (close) _close();
        }
    }

    private CpuDiagnosticSample Collect(CancellationToken token)
    {
        // Task Scheduler queries are comparatively expensive. Keep them out of the
        // interval between the OS and MSR readings and away from the fast path.
        if (_cachedTuners is null || _time.GetElapsedTime(_lastProbe) >= TimeSpan.FromMinutes(1))
        {
            _cachedTuners = TryRead(_tuners) ?? new CpuTunerStatus();
            _lastProbe = _time.GetTimestamp();
        }
        token.ThrowIfCancellationRequested();
        var xtu = _xtu?.Value ?? new();
        token.ThrowIfCancellationRequested();
        var voltage = _voltage is null ? null : TryRead(_voltage);
        var os = TryRead(_os) ?? new CpuOsReading();
        var msr = TryRead(_msr) ?? new CpuMsrReading { Status = "unavailable" };
        var timestamp = _time.GetLocalNow();
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // A plausibility warning only for the validated H-series reader. This
            // never changes policy or attempts to infer an IMON correction.
            _lowPowerCount = os.BusyPercent >= 90 && os.FrequencyMhz >= 3000 &&
                msr.PackageWatts is >= 0 and < 12 ? Math.Min(3, _lowPowerCount + 1) : 0;
            var sample = new CpuDiagnosticSample(timestamp, os, msr, _cachedTuners, _lowPowerCount == 3)
            {
                Xtu = xtu, Voltage = voltage ?? new()
            };
            if (_history.Count == Capacity) _history.Dequeue();
            _history.Enqueue(sample);
            return sample;
        }
    }

    private static T? TryRead<T>(Func<T> read) where T : class
    {
        try { return read(); }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
        {
            // An unavailable third-party reader must not take down the other sources.
            return null;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_sampling) return; // the in-flight reader owns final disposal
        }
        _close();
    }

    public Task ExportAsync(string fullPath, CancellationToken cancellationToken = default)
    {
        var snapshot = History;
        if (snapshot.Count == 0) throw new InvalidOperationException("No CPU samples to export.");
        if (!Path.IsPathFullyQualified(fullPath) ||
            !string.Equals(Path.GetExtension(fullPath), ".csv", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a CSV file.", nameof(fullPath));
        return Task.Run(async () =>
        {
            var tmp = Path.Combine(Path.GetDirectoryName(fullPath)!, $".{Guid.NewGuid():N}.tmp");
            try
            {
                await File.WriteAllTextAsync(tmp, FormatCsv(snapshot), new UTF8Encoding(true), cancellationToken)
                    .ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(tmp, fullPath, overwrite: true);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }, cancellationToken);
    }

    internal static string FormatCsv(IReadOnlyList<CpuDiagnosticSample> samples)
    {
        static string N(double? v) => v is double x && double.IsFinite(x)
            ? x.ToString("0.###", CultureInfo.InvariantCulture) : "";
        static string B(bool? b) => b switch { true => "1", false => "0", null => "" };
        static string Series(IEnumerable<double?> values) => string.Join('|', values.Select(N));
        // All cells are either numbers, fixed tokens or pipe-delimited numeric series.
        // No paths, user input, process names or task commands are written.
        var csv = new StringBuilder("Time,BusyPct,UtilityPct,OS_MHz,EffectiveMHz,C0Pct,MSR,IA_EDP,IA_MaxTurbo," +
            "IA_EDP_Log,IA_PL1,IA_PL2,IA_Thermal,IA_PROCHOT,Ring_EDP,Ring_EDP_Log,PL1_W,PL2_W,ReportedPackage_W,PowerSuspect," +
            "TurboRatios,VRConfig_Raw,LogicalMHz,LogicalBusyPct,TSRunning,TSTaskFound,TSTaskEnabled," +
            "TSConfig,TSVoltageSettings,TSPowerSettings,XTURunning,XTUServiceRunning,MemoryModules,MemoryGiB," +
            "IA_VRThermal,IA_VRTDC,Ring_VRThermal,Ring_VRTDC,IA_RATL,VRConfigLocked,SampledProcessor," +
            "CoreCurrentLimit,CoreCrossDomain,HWiNFO_Core_mV,HWiNFO_Cache_mV,TS_Profile1_Core_mV,TS_Profile1_Cache_mV," +
            "XTU_RestrictedThisBoot,XTU_LogLocalTime,XTU_BootCore_mV,XTU_BootCache_mV,HardwareBusyMHz\r\n");
        foreach (var sample in samples)
        {
            var (at, os, m, t, suspect) = sample;
            csv.AppendJoin(',', at.ToString("O", CultureInfo.InvariantCulture),
                N(os.BusyPercent), N(os.UtilityPercent), N(os.FrequencyMhz),
                N(m.Activity?.EffectiveMhz ?? os.EffectiveMhz), N(m.Activity?.C0Percent ?? os.C0Percent),
                m.Status, B(m.Edp), B(m.EdpLog), B(m.MaxTurbo), B(m.Pl1), B(m.Pl2), B(m.Thermal), B(m.Prochot),
                B(m.RingEdp), B(m.RingEdpLog),
                N(m.Pl1Watts), N(m.Pl2Watts), N(m.PackageWatts), B(suspect), string.Join('|', m.TurboRatios),
                m.VrRaw ?? "", Series(os.LogicalMhz), Series(os.LogicalBusyPercent),
                B(t.ThrottleStopRunning), B(t.TaskFound), B(t.TaskEnabled), B(t.HasConfig),
                B(t.HasVoltageSettings), B(t.HasPowerSettings), B(t.XtuRunning), B(t.XtuServiceRunning),
                N(os.MemoryModules), N(os.MemoryTotalGiB), B(m.VrThermal), B(m.VrTdc), B(m.RingVrThermal),
                B(m.RingVrTdc), B(m.Ratl), B(m.VrConfigLocked), N(m.SampledProcessor), B(m.CurrentLimit),
                B(m.CrossDomain), N(sample.Voltage.CoreMv), N(sample.Voltage.CacheMv), N(t.SavedCoreMv),
                N(t.SavedCacheMv), B(sample.Xtu.RestrictedThisBoot),
                sample.Xtu.LogTime?.ToString("s", CultureInfo.InvariantCulture) ?? "",
                N(sample.Xtu.CoreMv), N(sample.Xtu.CacheMv), N(m.Activity?.BusyMhz)).Append("\r\n");
        }
        return csv.ToString();
    }
}
