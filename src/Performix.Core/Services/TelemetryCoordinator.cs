namespace PreySense.Core.Services;

using System;
using System.Diagnostics;
using System.Threading;

[Flags]
public enum TelemetryDemand
{
    None = 0,
    MainWindow = 1 << 0,
    Overlay = 1 << 1,
    FanController = 1 << 2,
    /// <summary>Load metrics for the fan scheduler predictive layer (CPU/GPU usage only).</summary>
    FanScheduler = 1 << 3,
    /// <summary>Keep the shared heartbeat alive without requiring a sensor read.</summary>
    ForegroundFanBindings = 1 << 4,
    /// <summary>Closed-loop feedback for the active curve only.</summary>
    FanRpmFeedback = 1 << 5
}

public readonly record struct FrameTelemetry(double? FramesPerSecond, double? FrameTimeMilliseconds, int? ProcessId);

public readonly record struct TelemetrySnapshot(
    long TimestampTicks,
    int? CpuUsage,
    int? CpuMaxCoreUsage,
    int? CpuPCoreUsage,
    int? CpuECoreUsage,
    int? RamUsage,
    int? RamUsedMb,
    int? CpuTemp,
    int? GpuTemp,
    int? CpuRpm,
    int? GpuRpm,
    int CpuFanMaxRpm,
    int GpuFanMaxRpm,
    float? CpuPkgPowerWatts,
    float? GpuPowerWatts,
    float? CpuVoltage,
    float? GpuVoltage,
    int? CpuClockMhz,
    int? ECoreClockMhz,
    int? GpuClockMhz,
    int? GpuUsage,
    int? VramUsedMb,
    int? VramTotalMb,
    int? VramSpeedMhz,
    bool GpuInUse,
    float BatteryPercent,
    bool IsAcConnected,
    PowerSourceKind PowerSource,
    bool IsValid,
    bool IsFanOnly = false,
    long ThermalTimestampTicks = 0,
    int? RamSpeedMhz = null,
    float? GpuHotspotTemp = null,
    float? GpuPowerLimitWatts = null,
    ulong? GpuThrottleReasons = null,
    int? CpuActiveFrequencyMhz = null,
    int? CpuEffectiveFrequencyMhz = null,
    int? CpuPl1Watts = null,
    int? CpuPl2Watts = null,
    float? GpuMemoryTemp = null,
    int? GpuActiveClockMhz = null,
    double? FramesPerSecond = null,
    double? FrameTimeMilliseconds = null,
    int? FrameProcessId = null,
    string? DisplayGpuName = null)
{
    public long EffectiveThermalTicks => ThermalTimestampTicks > 0 ? ThermalTimestampTicks : TimestampTicks;

    public static readonly TelemetrySnapshot Empty = new(
        TimestampTicks: 0,
        CpuUsage: null,
        CpuMaxCoreUsage: null,
        CpuPCoreUsage: null,
        CpuECoreUsage: null,
        RamUsage: null,
        RamUsedMb: null,
        CpuTemp: null,
        GpuTemp: null,
        GpuHotspotTemp: null,
        CpuRpm: null,
        GpuRpm: null,
        CpuFanMaxRpm: -1,
        GpuFanMaxRpm: -1,
        CpuPkgPowerWatts: null,
        GpuPowerWatts: null,
        GpuPowerLimitWatts: null,
        CpuVoltage: null,
        GpuVoltage: null,
        CpuClockMhz: null,
        ECoreClockMhz: null,
        CpuActiveFrequencyMhz: null,
        CpuEffectiveFrequencyMhz: null,
        CpuPl1Watts: null,
        CpuPl2Watts: null,
        GpuClockMhz: null,
        GpuUsage: null,
        VramUsedMb: null,
        VramTotalMb: null,
        VramSpeedMhz: null,
        GpuThrottleReasons: null,
        GpuInUse: false,
        BatteryPercent: float.NaN,
        IsAcConnected: false,
        PowerSource: PowerSourceKind.Ac,
        IsValid: false,
        IsFanOnly: false,
        ThermalTimestampTicks: 0);

    public TelemetrySnapshot WithFanTemperatures(int? cpuTemp, int? gpuTemp, long fanTimestampTicks,
        int? cpuRpm = null, int? gpuRpm = null) => this with
    {
        ThermalTimestampTicks = fanTimestampTicks,
        CpuTemp = cpuTemp,
        GpuTemp = gpuTemp,
        // Never promote the previous UI sample's RPM to the new thermal timestamp.
        CpuRpm = cpuRpm,
        GpuRpm = gpuRpm,
        IsValid = IsValid || (cpuTemp > 0 || gpuTemp > 0),
        IsFanOnly = true
    };

    internal TelemetrySnapshot ExpireFanFeedback(long now, double maxAgeSeconds)
    {
        // A hidden window can have fresh fan feedback but no full UI timestamp.
        if ((CpuRpm.HasValue || GpuRpm.HasValue) &&
            (EffectiveThermalTicks <= 0 || Stopwatch.GetElapsedTime(EffectiveThermalTicks, now).TotalSeconds > maxAgeSeconds))
            return this with { CpuRpm = null, GpuRpm = null };
        return this;
    }

    public TelemetrySnapshot ExpireFullTelemetryIfStale(long now, double maxAgeSeconds = 4.0, Func<long>? timestampProvider = null)
    {
        var current = ExpireFanFeedback(now, maxAgeSeconds);
        if (TimestampTicks <= 0) return current;
        double age = timestampProvider != null
            ? (double)(now - TimestampTicks) / Stopwatch.Frequency
            : Stopwatch.GetElapsedTime(TimestampTicks, now).TotalSeconds;

        if (age > maxAgeSeconds)
        {
            return current with
            {
                CpuUsage = null,
                CpuMaxCoreUsage = null,
                CpuPCoreUsage = null,
                CpuECoreUsage = null,
                RamUsage = null,
                RamUsedMb = null,
                CpuPkgPowerWatts = null,
                CpuPl1Watts = null,
                CpuPl2Watts = null,
                GpuPowerWatts = null,
                GpuPowerLimitWatts = null,
                CpuVoltage = null,
                GpuVoltage = null,
                CpuClockMhz = null,
                ECoreClockMhz = null,
                CpuActiveFrequencyMhz = null,
                CpuEffectiveFrequencyMhz = null,
                GpuClockMhz = null,
                GpuActiveClockMhz = null,
                GpuUsage = null,
                GpuHotspotTemp = null,
                GpuMemoryTemp = null,
                GpuThrottleReasons = null,
                VramUsedMb = null,
                VramTotalMb = null,
                VramSpeedMhz = null,
                FramesPerSecond = null,
                FrameTimeMilliseconds = null,
                FrameProcessId = null,
                DisplayGpuName = null,
                TimestampTicks = 0
            };
        }
        return current;
    }

    public HardwareTelemetry ToHardwareTelemetry() => new(
        CpuTemp: CpuTemp ?? -1,
        GpuTemp: GpuTemp ?? -1,
        CpuRpm: CpuRpm ?? -1,
        GpuRpm: GpuRpm ?? -1,
        CpuFanMaxRpm: CpuFanMaxRpm,
        GpuFanMaxRpm: GpuFanMaxRpm,
        BatteryPercent: BatteryPercent,
        IsAcConnected: IsAcConnected,
        BatteryDischargeRateMw: 0,
        CpuPkgPowerWatts: CpuPkgPowerWatts,
        PowerSource: PowerSource
    );
}

public static class TelemetryInstrumentation
{
    public static long EcThermalReadCount;
    public static long GpuTelemetryReadCount;
    public static long CpuTelemetryReadCount;
    public static long RamTelemetryReadCount;
    public static long TotalSnapshotsProduced;
    public static long TotalSnapshotsDelivered;

    public static void Reset()
    {
        Interlocked.Exchange(ref EcThermalReadCount, 0);
        Interlocked.Exchange(ref GpuTelemetryReadCount, 0);
        Interlocked.Exchange(ref CpuTelemetryReadCount, 0);
        Interlocked.Exchange(ref RamTelemetryReadCount, 0);
        Interlocked.Exchange(ref TotalSnapshotsProduced, 0);
        Interlocked.Exchange(ref TotalSnapshotsDelivered, 0);
    }
}

/// <summary>
/// Central, demand-driven telemetry coordinator for PreySense.
/// Replaces duplicate polling timers in MainWindow and HardwareOverlay with a single,
/// synchronized hardware sampling producer that distributes immutable snapshots to subscribers.
/// </summary>
public static class TelemetryCoordinator
{
    private static readonly object SyncLock = new();
    private static readonly System.Timers.Timer MasterTimer = new(1000) { AutoReset = false };
    private static int _demandMask;
    private static int _pollInProgress;
    private static int _cycleInProgress;
    private static TelemetrySnapshot _currentSnapshot = TelemetrySnapshot.Empty;
    private static long _lastPollTicks;
    // A read started before resume must not repopulate the cleared cache, even if
    // its hardware call returns a timestamp that appears fresh after wake.
    private static int _snapshotGeneration;
    // A full MCP read may take longer than the timer interval. Give the next hardware turn
    // to the fan poll even when a client immediately asks for another full sample.
    private static (TelemetryMetrics Metrics, TelemetrySnapshot Snapshot, long Completed)? _awaitingFanPoll;
    private const double OnDemandFreshnessSeconds = 1.5;

    private const double StaleSnapshotSeconds = 4.0;
    private const double MaxThermalStalenessSeconds = 3.0;
    private const double MinDemandPollIntervalSeconds = 1.0;

    private static Func<TelemetrySnapshot>? _customFullSampler;
    private static Func<TelemetrySnapshot>? _customFanOnlySampler;
    private static Func<long>? _customTimestampProvider;
    private static Func<TelemetryMetrics, bool, TelemetrySnapshot>? _metricSampler;
    private static Func<FrameTelemetry>? _frameSampler;

    /// <summary>
    /// Shared hardware telemetry snapshot for fan control, power transitions, and both UIs.
    /// Fired immediately upon completion of a hardware poll cycle.
    /// </summary>
    public static event Action<TelemetrySnapshot>? SnapshotAvailable;

    // Lightweight overlay visibility/FPS work shares the same timer, even while sensors are idle.
    public static event Action? Heartbeat;
    private static volatile bool _overlayActive;
    private static TelemetryMetrics _overlayMetrics;
    public const TelemetryMetrics MainWindowMetrics = TelemetryMetrics.Temperatures | TelemetryMetrics.CpuFanRpm | TelemetryMetrics.GpuFanRpm | TelemetryMetrics.DisplayAdapter;

    /// <summary>
    /// Metrics the main window asks for on top of <see cref="MainWindowMetrics"/>: CPU / GPU
    /// usage and clocks, which the status bar can show (Personalisation → Interface → status
    /// bar fields). Empty by default, so a run that never turns those fields on samples exactly
    /// what it sampled before — this is a demand rather than a constant on purpose, because a
    /// sensor nobody displays must not be polled. The readings come from the same
    /// TelemetryCollector path the overlay already uses (CpuUsageMonitor, the CPU driver clocks,
    /// NVAPI / NVML), so there is no second source.
    /// </summary>
    private static TelemetryMetrics _mainWindowExtraMetrics;

    public static TelemetryMetrics MainWindowExtraMetrics
    {
        get
        {
            lock (SyncLock) return _mainWindowExtraMetrics;
        }
    }

    /// <summary>Replaces the extra metrics; non-hardware flags are dropped.</summary>
    public static void SetMainWindowExtraMetrics(TelemetryMetrics metrics)
    {
        lock (SyncLock)
        {
            TelemetryMetrics extra = metrics & TelemetryMetrics.Hardware;
            if (_mainWindowExtraMetrics == extra) return;
            _mainWindowExtraMetrics = extra;
            ScheduleNextMasterTick();
        }
    }

    public static TelemetryMetrics RequestedMetrics
    {
        get
        {
            lock (SyncLock)
            {
                var demand = (TelemetryDemand)_demandMask;
                var metrics = _overlayActive ? TelemetryMetrics.FrameRate : TelemetryMetrics.None;
                if (demand.HasFlag(TelemetryDemand.MainWindow)) metrics |= MainWindowMetrics | _mainWindowExtraMetrics;
                if (demand.HasFlag(TelemetryDemand.Overlay)) metrics |= _overlayMetrics;
                if (demand.HasFlag(TelemetryDemand.FanController))
                {
                    metrics |= TelemetryMetrics.Temperatures;
                    if (demand.HasFlag(TelemetryDemand.FanRpmFeedback))
                        metrics |= TelemetryMetrics.CpuFanRpm | TelemetryMetrics.GpuFanRpm;
                }
                return metrics;
            }
        }
    }

    public static void SetOverlayMetrics(TelemetryMetrics metrics)
    {
        lock (SyncLock)
        {
            _overlayMetrics = metrics & TelemetryMetrics.Hardware;
            ScheduleNextMasterTick();
        }
    }


    public static TelemetrySnapshot CurrentSnapshot
    {
        get
        {
            lock (SyncLock)
            {
                if (_currentSnapshot.IsValid)
                {
                    long now = _customTimestampProvider != null ? _customTimestampProvider() : Stopwatch.GetTimestamp();
                    return _currentSnapshot.ExpireFullTelemetryIfStale(now, StaleSnapshotSeconds, _customTimestampProvider);
                }
                return _currentSnapshot;
            }
        }
    }

    public static bool IsSnapshotExpired(double maxAgeSeconds = StaleSnapshotSeconds)
    {
        lock (SyncLock)
        {
            if (!_currentSnapshot.IsValid || _currentSnapshot.TimestampTicks <= 0)
                return true;

            long now = _customTimestampProvider != null ? _customTimestampProvider() : Stopwatch.GetTimestamp();
            double ageSeconds = _customTimestampProvider != null
                ? (double)(now - _currentSnapshot.TimestampTicks) / Stopwatch.Frequency
                : Stopwatch.GetElapsedTime(_currentSnapshot.TimestampTicks, now).TotalSeconds;

            return ageSeconds > maxAgeSeconds;
        }
    }

    public static bool IsThermalExpired(double maxAgeSeconds = MaxThermalStalenessSeconds)
    {
        lock (SyncLock)
        {
            if (!_currentSnapshot.IsValid)
                return true;

            long ticks = _currentSnapshot.EffectiveThermalTicks;
            if (ticks <= 0) return true;

            long now = _customTimestampProvider != null ? _customTimestampProvider() : Stopwatch.GetTimestamp();
            double ageSeconds = _customTimestampProvider != null
                ? (double)(now - ticks) / Stopwatch.Frequency
                : Stopwatch.GetElapsedTime(ticks, now).TotalSeconds;

            return ageSeconds > maxAgeSeconds;
        }
    }

    public static bool HasActiveDemand => Volatile.Read(ref _demandMask) != 0 || _overlayActive;
    public static bool HasUiDemand => _overlayActive || (Volatile.Read(ref _demandMask) & (int)(TelemetryDemand.MainWindow | TelemetryDemand.Overlay)) != 0;
    public static bool HasFanOnlyDemand => HasActiveDemand && !HasUiDemand;
    public static TelemetryDemand ActiveDemand => (TelemetryDemand)Volatile.Read(ref _demandMask);

    static TelemetryCoordinator()
    {
        // Timer ticks and explicit requests use the same rate and concurrency limits.
        MasterTimer.Elapsed += (_, _) => RunMasterCycle();
    }

    internal static void RunMasterCycle()
    {
        if (Interlocked.Exchange(ref _cycleInProgress, 1) != 0) return;
        try
        {
            var heartbeat = Heartbeat;
            if (heartbeat != null)
                foreach (Action subscriber in heartbeat.GetInvocationList())
                {
                    try { subscriber(); }
                    catch (Exception ex) { AppLogger.Log($"Telemetry heartbeat failed: {ex.Message}"); }
                }
            // An overlay refresh failure must not prevent temperature sampling for custom fans.
            Poll();
        }
        catch (Exception ex) { AppLogger.Log($"Telemetry cycle failed: {ex.Message}"); }
        finally
        {
            Volatile.Write(ref _cycleInProgress, 0);
            ScheduleNextMasterTick();
        }
    }

    private static void ScheduleNextMasterTick()
    {
        lock (SyncLock)
        {
            bool needsHardware = (RequestedMetrics & TelemetryMetrics.Hardware) != TelemetryMetrics.None &&
                (_metricSampler != null || _customFullSampler != null || _customFanOnlySampler != null);
            if (!_overlayActive && !needsHardware && !ActiveDemand.HasFlag(TelemetryDemand.ForegroundFanBindings))
            {
                MasterTimer.Stop();
                return;
            }
            if (Volatile.Read(ref _cycleInProgress) == 0 && !MasterTimer.Enabled) MasterTimer.Start();
        }
    }

    // Active means the visible overlay actually requests FPS, not merely that a window exists.
    public static void SetOverlayActive(bool active)
    {
        lock (SyncLock)
        {
            _overlayActive = active;
            ScheduleNextMasterTick();
        }
    }

    public static void SetDemand(TelemetryDemand demand, bool active)
        => ReplaceDemand(demand, active ? demand : TelemetryDemand.None);

    public static void SetFanDemand(bool temperatures, bool closedLoop, bool foregroundBindings)
    {
        const TelemetryDemand fanFlags = TelemetryDemand.FanController | TelemetryDemand.FanRpmFeedback |
                                         TelemetryDemand.ForegroundFanBindings;
        var enabled = temperatures ? TelemetryDemand.FanController : TelemetryDemand.None;
        if (temperatures && closedLoop) enabled |= TelemetryDemand.FanRpmFeedback;
        if (foregroundBindings) enabled |= TelemetryDemand.ForegroundFanBindings;
        ReplaceDemand(fanFlags, enabled);
    }

    private static void ReplaceDemand(TelemetryDemand mask, TelemetryDemand enabled)
    {
        lock (SyncLock)
        {
            int oldMask = _demandMask;
            int newMask = (oldMask & ~(int)mask) | (int)enabled;
            if (oldMask == newMask) return;
            Volatile.Write(ref _demandMask, newMask);
            if ((newMask & (int)TelemetryDemand.FanController) == 0) _awaitingFanPoll = null;
            ScheduleNextMasterTick();
        }
    }

    public static void ConfigureMetricSampler(Func<TelemetryMetrics, bool, TelemetrySnapshot> sampler, Func<long>? timestampProvider = null)
    {
        ArgumentNullException.ThrowIfNull(sampler);
        lock (SyncLock)
        {
            _metricSampler = sampler;
            _awaitingFanPoll = null;
            _customFullSampler = _customFanOnlySampler = null;
            _customTimestampProvider = timestampProvider;
            ScheduleNextMasterTick();
        }
    }

    public static void ConfigureFrameSampler(Func<FrameTelemetry>? sampler)
    {
        lock (SyncLock)
        {
            _frameSampler = sampler;
            ScheduleNextMasterTick();
        }
    }

    public static void ConfigureSampler(
        Func<TelemetrySnapshot>? fullSampler,
        Func<TelemetrySnapshot>? fanOnlySampler = null,
        Func<long>? timestampProvider = null)
    {
        lock (SyncLock)
        {
            _customFullSampler = fullSampler;
            _customFanOnlySampler = fanOnlySampler;
            _awaitingFanPoll = null;
            _customTimestampProvider = timestampProvider;

            _metricSampler = null;
            ScheduleNextMasterTick();
        }
    }

    public static void Reset()
    {
        lock (SyncLock)
        {
            MasterTimer.Stop();

            SnapshotAvailable = null;
            Heartbeat = null;
            _overlayActive = false;
            _overlayMetrics = TelemetryMetrics.None;
            _mainWindowExtraMetrics = TelemetryMetrics.None;
            _customFullSampler = null;
            _customFanOnlySampler = null;
            _customTimestampProvider = null;
            _metricSampler = null;
            _frameSampler = null;
            _currentSnapshot = TelemetrySnapshot.Empty;
            _snapshotGeneration++;
            _lastPollTicks = 0;
            _awaitingFanPoll = null;
            Volatile.Write(ref _demandMask, 0);
            Interlocked.Exchange(ref _pollInProgress, 0);
            TelemetryInstrumentation.Reset();
        }
    }

    public static void InvalidateCurrentSnapshot()
    {
        lock (SyncLock)
        {
            _currentSnapshot = TelemetrySnapshot.Empty;
            _snapshotGeneration++;
            _awaitingFanPoll = null;
        }
    }

    /// <summary>Reads the shared thermal snapshot without issuing hardware queries.</summary>
    public static HardwareTelemetry GetFanTemperaturesSnapshot() =>
        IsThermalExpired(MaxThermalStalenessSeconds)
            ? new HardwareTelemetry(-1, -1, -1, -1, -1, -1, float.NaN, false, 0, PowerSource: PowerSourceKind.Unknown)
            : CurrentSnapshot.ToHardwareTelemetry();

    private static TelemetrySnapshot OnDemandFallback(TelemetryMetrics requested)
    {
        lock (SyncLock)
        {
            long now = _customTimestampProvider?.Invoke() ?? Stopwatch.GetTimestamp();
            if (_awaitingFanPoll is { } cached && cached.Snapshot.IsValid &&
                (cached.Metrics & requested) == requested &&
                Stopwatch.GetElapsedTime(cached.Completed, now).TotalSeconds <= OnDemandFreshnessSeconds)
                return cached.Snapshot;

            // RPM belongs to the thermal sample, including a fan-only closed-loop poll.
            return CurrentSnapshot.ExpireFanFeedback(now, OnDemandFreshnessSeconds);
        }
    }

    /// <summary>
    /// Performs a single on-demand hardware sample without modifying <see cref="ActiveDemand"/>
    /// or starting <see cref="MasterTimer"/>. Intended for infrequent external callers (such as
    /// the local MCP bridge) when UI polling may be idle.
    /// </summary>
    public static TelemetrySnapshot SampleOnDemand(TelemetryMetrics metrics)
    {
        TelemetryMetrics hardwareMetrics = metrics & TelemetryMetrics.Hardware;
        if (hardwareMetrics == TelemetryMetrics.None)
            return CurrentSnapshot;

        Func<TelemetryMetrics, bool, TelemetrySnapshot>? metricSampler;
        Func<TelemetrySnapshot>? fullSampler;
        int generation;
        lock (SyncLock)
        {
            generation = _snapshotGeneration;
            if (_awaitingFanPoll.HasValue)
                return OnDemandFallback(hardwareMetrics);
            metricSampler = _metricSampler;
            fullSampler = _customFullSampler;
        }

        if (metricSampler == null && fullSampler == null)
            return CurrentSnapshot;

        // Don't queue external readers ahead of the shared temperature sampler. Check
        // under the lease too, in case fan control started while we waited for the gate.
        using var lease = HardwareOperationGate.TryEnterTelemetry(
            ActiveDemand.HasFlag(TelemetryDemand.FanController) ? 0 : 200);
        if (lease == null)
            return OnDemandFallback(hardwareMetrics);

        lock (SyncLock)
        {
            if (_awaitingFanPoll.HasValue ||
                (ActiveDemand.HasFlag(TelemetryDemand.FanController) && Volatile.Read(ref _pollInProgress) != 0))
                return OnDemandFallback(hardwareMetrics);
        }

        var sample = TelemetrySnapshot.Empty;
        try
        {
            sample = metricSampler != null
                ? metricSampler(hardwareMetrics, false)
                : fullSampler!();
            lock (SyncLock)
                return generation == _snapshotGeneration ? sample : TelemetrySnapshot.Empty;
        }
        catch (Exception ex)
        {
            AppLogger.Log($"On-demand telemetry sample failed: {ex.Message}");
            return OnDemandFallback(hardwareMetrics);
        }
        finally
        {
            // Even a failed or slow MCP read yields the next turn. Never publish the
            // external sample as a new controller tick or advance the shared poll clock.
            lock (SyncLock)
            {
                if (generation == _snapshotGeneration && ActiveDemand.HasFlag(TelemetryDemand.FanController))
                    _awaitingFanPoll = (hardwareMetrics, sample, _customTimestampProvider?.Invoke() ?? Stopwatch.GetTimestamp());
            }
        }
    }

    /// <summary>Samples once at most per second, including explicit requests and timer ticks.</summary>
    public static void Poll()
    {
        if (!HasActiveDemand || RequestedMetrics == TelemetryMetrics.None) return;
        if (Interlocked.Exchange(ref _pollInProgress, 1) != 0) return;

        Func<TelemetrySnapshot>? fullSampler;
        Func<TelemetrySnapshot>? fanOnlySampler;
        Func<TelemetryMetrics, bool, TelemetrySnapshot>? metricSampler;
        Func<FrameTelemetry>? frameSampler;
        TelemetryMetrics metrics;
        bool uiDemand;
        bool wantsFrames;
        int generation;
        Func<long>? timestampProvider;
        lock (SyncLock)
        {
            generation = _snapshotGeneration;
            timestampProvider = _customTimestampProvider;
            metrics = RequestedMetrics;
            wantsFrames = (metrics & TelemetryMetrics.FrameRate) != 0;
            metrics &= TelemetryMetrics.Hardware;
            uiDemand = HasUiDemand;
            fullSampler = _customFullSampler;
            fanOnlySampler = _customFanOnlySampler;
            metricSampler = _metricSampler;
            frameSampler = wantsFrames ? _frameSampler : null;
            if ((!wantsFrames && metrics == TelemetryMetrics.None) ||
                (!wantsFrames && metricSampler == null && fullSampler == null && fanOnlySampler == null))
            {
                Volatile.Write(ref _pollInProgress, 0);
                return;
            }
            long now = _customTimestampProvider != null ? _customTimestampProvider() : Stopwatch.GetTimestamp();
            if (_lastPollTicks > 0 && (double)(now - _lastPollTicks) / Stopwatch.Frequency < MinDemandPollIntervalSeconds)
            {
                Volatile.Write(ref _pollInProgress, 0);
                return;
            }
        }

        var snapshot = TelemetrySnapshot.Empty;
        bool producedSnapshot = false;
        bool sampled = false;
        bool sampledTemperatures = false;
        try
        {
            if (metrics != TelemetryMetrics.None && (metricSampler != null || fullSampler != null || fanOnlySampler != null))
            {
                using var lease = HardwareOperationGate.TryEnterTelemetry(50);
                if (lease == null)
                {
                    lock (SyncLock)
                    {
                        snapshot = _currentSnapshot;
                        if (IsThermalExpired(MaxThermalStalenessSeconds))
                        {
                            long now = _customTimestampProvider != null ? _customTimestampProvider() : Stopwatch.GetTimestamp();
                            snapshot = snapshot.ExpireFullTelemetryIfStale(now, StaleSnapshotSeconds, _customTimestampProvider)
                                .WithFanTemperatures(-1, -1, 0) with { IsValid = false };
                            producedSnapshot = true;
                        }
                    }
                }
                else
                {
                    sampled = true;
                    snapshot = metricSampler != null ? metricSampler(metrics, !uiDemand)
                        : uiDemand ? (fullSampler ?? fanOnlySampler!)() : (fanOnlySampler ?? fullSampler!)();
                    sampledTemperatures = (metrics & TelemetryMetrics.Temperatures) == TelemetryMetrics.Temperatures;
                    if (!uiDemand && snapshot.IsFanOnly)
                    {
                        lock (SyncLock)
                        {
                            if (_currentSnapshot.IsValid)
                            {
                                long now = _customTimestampProvider != null ? _customTimestampProvider() : Stopwatch.GetTimestamp();
                                snapshot = _currentSnapshot.ExpireFullTelemetryIfStale(now, StaleSnapshotSeconds, _customTimestampProvider)
                                    .WithFanTemperatures(snapshot.CpuTemp, snapshot.GpuTemp, snapshot.EffectiveThermalTicks,
                                        snapshot.CpuRpm, snapshot.GpuRpm);
                            }
                        }
                    }
                    producedSnapshot = true;
                }
            }
            if (wantsFrames)
            {
                sampled = true;
                // FPS counters and hardware sensors are sampled only here, on the same one-second path.
                FrameTelemetry frame = default;
                try { frame = frameSampler?.Invoke() ?? default; }
                catch (Exception ex) { AppLogger.Error($"Frame telemetry failed: {ex}"); }
                snapshot = snapshot with
                {
                    FramesPerSecond = frame.FramesPerSecond,
                    FrameTimeMilliseconds = frame.FrameTimeMilliseconds,
                    FrameProcessId = frame.ProcessId,
                    TimestampTicks = snapshot.TimestampTicks > 0 ? snapshot.TimestampTicks : timestampProvider?.Invoke() ?? Stopwatch.GetTimestamp(),
                    IsValid = snapshot.IsValid || metrics == TelemetryMetrics.None,
                    IsFanOnly = false
                };
                producedSnapshot = true;
            }
            else snapshot = snapshot with { FramesPerSecond = null, FrameTimeMilliseconds = null, FrameProcessId = null };
            if (producedSnapshot)
            {
                lock (SyncLock)
                {
                    if (generation != _snapshotGeneration) return;
                    long completed = _customTimestampProvider?.Invoke() ?? Stopwatch.GetTimestamp();
                    snapshot = snapshot.ExpireFanFeedback(completed, MaxThermalStalenessSeconds);
                    _currentSnapshot = snapshot;
                    if (sampledTemperatures) _awaitingFanPoll = null;
                    // A busy hardware gate only invalidates stale data; it does not consume a sampling interval.
                    if (sampled) _lastPollTicks = completed;
                }
                Interlocked.Increment(ref TelemetryInstrumentation.TotalSnapshotsProduced);
            }
        }
        finally { Volatile.Write(ref _pollInProgress, 0); }

        if (!producedSnapshot) return;
        var handler = SnapshotAvailable;
        if (handler == null) return;
        foreach (Action<TelemetrySnapshot> subscriber in handler.GetInvocationList())
        {
            if (generation != Volatile.Read(ref _snapshotGeneration)) return;
            try
            {
                subscriber(snapshot);
                Interlocked.Increment(ref TelemetryInstrumentation.TotalSnapshotsDelivered);
            }
            catch (Exception ex) { Debug.WriteLine($"[TelemetryCoordinator] Subscriber failed: {ex.Message}"); }
        }
    }
}


