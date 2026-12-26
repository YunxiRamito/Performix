using System;
using System.Threading.Tasks;
using PreySense.Core.Services;
using PreySense.Mode;

namespace PreySense.Frontend.ViewModels;

public partial class MainViewModel
{
    public string[] FanCurveModeNames { get; } = { "Eco", "Quiet", "Balanced", "Performance", "Turbo" };

    private readonly object _fanControlGate = new();
    private readonly FanCurveFollower _fanFollower = new();
    private readonly FanScheduler _fanScheduler = new();
    private FanCurveProfile? _runningFanProfile;
    private byte _runningFanProfileMode = 0xFF;
    private byte _fanBoundProfileMode = 0xFF;
    private int? _sentCpuFan, _sentGpuFan;
    private bool _sentMaxFanMode, _fanOverrideActive, _autoFanModeApplied, _fanWriteFailed;
    private long _fanModeSettlesAt;
    private long _fanWriteSuspendUntil;
    private bool _fanSnapshotsSubscribed;
    private bool _foregroundFanSubscribed;
    private readonly Func<string?> _readForegroundProcess = ForegroundProcessReader.GetForegroundProcessName;
    private object? _foregroundBindingsGate;
    private System.Collections.Generic.IReadOnlyDictionary<string, byte>? _foregroundFanBindingsCache;
    private (int Cpu, int Gpu)? _fanTransitionStart;
    private object? _activeRamp;
    private bool _fanStopping;

    private bool RequiresFanTemperatures
    {
        get
        {
            lock (_fanControlGate)
            {
                return !_fanWriteFailed && _runningFanProfile?.ControlMode is FanControlMode.Custom or FanControlMode.Curve;
            }
        }
    }

    private void UpdateFanDemand()
    {
        lock (_fanControlGate)
        {
            bool active = !_disposed && !_fanStopping && !_fanWriteFailed && _runningFanProfile != null;
            bool required = active && RequiresFanTemperatures;
            if (required != _fanSnapshotsSubscribed)
            {
                if (required) TelemetryCoordinator.SnapshotAvailable += OnFanSnapshot;
                else TelemetryCoordinator.SnapshotAvailable -= OnFanSnapshot;
                _fanSnapshotsSubscribed = required;
            }
            // Keep watching when the last binding was removed until the base mode is restored.
            bool watch = active && (_fanBoundProfileMode != _runningFanProfileMode ||
                                    GetCachedForegroundFanBindings().Count > 0);
            if (watch != _foregroundFanSubscribed)
            {
                if (watch) TelemetryCoordinator.Heartbeat += OnForegroundFanHeartbeat;
                else TelemetryCoordinator.Heartbeat -= OnForegroundFanHeartbeat;
                _foregroundFanSubscribed = watch;
            }
            TelemetryCoordinator.SetFanDemand(required, _runningFanProfile?.Scheduler.ClosedLoopEnabled == true, watch);
        }
    }

    private void OnFanSnapshot(TelemetrySnapshot snapshot)
    {
        if (!_disposed && _fanSnapshotsSubscribed)
            ProcessFanCurves(snapshot.ToHardwareTelemetry(), snapshot.CpuUsage, snapshot.GpuUsage,
                snapshot.CpuRpm, snapshot.GpuRpm);
    }

    private void DisposeFanTelemetry()
    {
        lock (_fanControlGate)
        {
            _activeRamp = null;
            TelemetryCoordinator.SnapshotAvailable -= OnFanSnapshot;
            TelemetryCoordinator.Heartbeat -= OnForegroundFanHeartbeat;
            _fanSnapshotsSubscribed = false;
            _foregroundFanSubscribed = false;
            TelemetryCoordinator.SetFanDemand(false, false, false);
        }
    }

    public int? AppliedCpuFanPercent
    {
        get { lock (_fanControlGate) return !_fanOverrideActive ? null : _sentMaxFanMode ? 100 : _sentCpuFan; }
    }
    public int? AppliedGpuFanPercent
    {
        get { lock (_fanControlGate) return !_fanOverrideActive ? null : _sentMaxFanMode ? 100 : _sentGpuFan; }
    }

    // Diagnostics must not queue behind a hardware write or reveal a bound process name.
    internal (byte Profile, FanControlMode Control, bool Bound, bool Paused)? ReadFanDiagnostics()
    {
        if (!System.Threading.Monitor.TryEnter(_fanControlGate)) return null;
        try
        {
            if (_runningFanProfile is null || _fanStopping || _disposed) return null;
            return (_fanBoundProfileMode, _runningFanProfile.ControlMode,
                _fanBoundProfileMode != _runningFanProfileMode, _fanWriteFailed);
        }
        finally { System.Threading.Monitor.Exit(_fanControlGate); }
    }

    public FanCurveProfile LoadFanProfile(byte mode) => FanCurveStorage.Load(mode);
    public void SaveFanProfile(byte mode, FanCurveProfile profile)
    {
        FanCurveStorage.Save(mode, profile);
        DiagnosticMessage = $"{ProfileManager.ModeToProfileName(mode)} fan settings saved.";
    }
    private void ResetFanFollower()
    {
        _activeRamp = null;
        // Keep the last successful command across rapid profile changes, but still force a
        // fresh write: switching Acer modes can return the fans to firmware control.
        if (!_fanOverrideActive || _fanWriteFailed) _fanTransitionStart = null;
        else if (_sentMaxFanMode) _fanTransitionStart = (100, 100);
        else if (_sentCpuFan is int cpu && _sentGpuFan is int gpu) _fanTransitionStart = (cpu, gpu);
        _fanFollower.Reset();
        _fanScheduler.Reset();
        _runningFanProfile?.Curve.Reset();
        _runningFanProfile = null;
        _runningFanProfileMode = 0xFF;
        _sentCpuFan = _sentGpuFan = null;
        _sentMaxFanMode = false;
        _fanWriteFailed = false;
        _autoFanModeApplied = false;
        // Keep override ownership until hardware successfully returns to Auto.
    }
    private void ProcessFanCurves(HardwareTelemetry telemetry,
        double? cpuLoadPercent = null, double? gpuLoadPercent = null,
        int? pipeCpuRpm = null, int? pipeGpuRpm = null)
    {
        if (_disposed) return;
        lock (_fanControlGate)
        {
            if (_disposed || _fanStopping || _fanWriteFailed || _runningFanProfile == null) return;
            if (_runningFanProfile.ControlMode == FanControlMode.Auto)
            {
                if (!_autoFanModeApplied)
                {
                    // Auto hands control back to firmware; one failure pauses (no OEM reclaim retries).
                    if (!_hw.SetFanMode(0)) { FanWriteFailed(); return; }
                    _fanOverrideActive = false;
                    _fanTransitionStart = null;
                    _autoFanModeApplied = true;
                    _sentCpuFan = _sentGpuFan = null;
                    UpdateFanDemand();
                }
                return;
            }
            if (_runningFanProfile.ControlMode == FanControlMode.Max)
            {
                if (!_sentMaxFanMode)
                {
                    _fanOverrideActive = true;
                    if (_hw.SetFanMode(1))
                    {
                        _sentMaxFanMode = _fanOverrideActive = true;
                        _autoFanModeApplied = false;
                        _sentCpuFan = _sentGpuFan = null;
                        UpdateFanDemand();
                    }
                    else FanWriteFailed();
                }
                return;
            }

            if (_runningFanProfile.ControlMode == FanControlMode.Curve)
            {
                long nowCurve = Environment.TickCount64;
                int gpuCurveTemp = telemetry.GpuTemp is > 0 and <= 125 ? telemetry.GpuTemp : 0;
                bool emergency = telemetry.CpuTemp is >= FanScheduler.CpuSafetyCelsius and <= 125
                    || gpuCurveTemp >= FanScheduler.GpuSafetyCelsius;
                if (!emergency && (nowCurve < _fanWriteSuspendUntil ||
                    !FanCurveProfile.ValidTemperatures(telemetry.CpuTemp, telemetry.GpuTemp)))
                {
                    _activeRamp = null;
                    return;
                }

                var curve = _runningFanProfile.Curve;
                if (_fanTransitionStart is { } start)
                {
                    curve.StartFrom(start.Cpu, start.Gpu, nowCurve);
                    _fanTransitionStart = null;
                }
                var (cpuDuty, gpuDuty) = curve.EvaluateForControl(telemetry.CpuTemp, gpuCurveTemp,
                    nowCurve, pipeCpuRpm, pipeGpuRpm, _runningFanProfile.Scheduler);

                WriteCurveDuty(cpuDuty, gpuDuty);
                if (!_fanWriteFailed && _fanSnapshotsSubscribed && curve.IsRamping && _activeRamp == null)
                {
                    _activeRamp = new object();
                    _ = ContinueFanRampAsync(curve, _activeRamp);
                }
                return;
            }

            long now = Environment.TickCount64;
            // Mode switch: pause both sides for ~300 ms so our writes do not fight the firmware policy.
            if (now < _fanWriteSuspendUntil) return;
            bool valid = FanCurveProfile.ValidTemperatures(telemetry.CpuTemp, telemetry.GpuTemp);
            if (now < _fanModeSettlesAt || !valid) return;
            int gpuTemp = telemetry.GpuTemp is > 0 and <= 125 ? telemetry.GpuTemp : 0;

            // GHelper-style overlay: load anticipation + safety cap + optional RPM closed loop.
            _fanScheduler.Settings = _runningFanProfile.Scheduler;
            var scheduled = _fanScheduler.Evaluate(
                new FanSchedulerInput(telemetry.CpuTemp, gpuTemp, cpuLoadPercent, gpuLoadPercent, pipeCpuRpm, pipeGpuRpm),
                _runningFanProfile, _fanFollower, now);
            int cpu = scheduled.CpuDuty;
            int gpu = scheduled.GpuDuty;

            if (_sentCpuFan == cpu && _sentGpuFan == gpu) return;
            _fanOverrideActive = true;
            if (_hw.SetFanSpeeds((byte)cpu, (byte)gpu))
            {
                _sentCpuFan = cpu; _sentGpuFan = gpu;
                _fanOverrideActive = true;
                _autoFanModeApplied = _sentMaxFanMode = false;
                AppLogger.Log($"[Fan] duty {cpu}/{gpu}% ({scheduled.Reason})");
            }
            else FanWriteFailed();
        }
    }

    // Called under _fanControlGate. Interpolation adds no WMI reads; identical commands are skipped.
    private void WriteCurveDuty(int cpu, int gpu)
    {
        if (_sentCpuFan == cpu && _sentGpuFan == gpu) return;
        _fanOverrideActive = true;
        if (!_hw.SetFanSpeeds((byte)cpu, (byte)gpu)) { FanWriteFailed(); return; }
        _sentCpuFan = cpu;
        _sentGpuFan = gpu;
        _autoFanModeApplied = _sentMaxFanMode = false;
        AppLogger.Log($"[Fan] curve duty {cpu}/{gpu}%");
    }

    private async Task ContinueFanRampAsync(ContinuousFanCurve curve, object run)
    {
        while (true)
        {
            await Task.Delay(ContinuousFanCurve.RampTickMs).ConfigureAwait(false);
            lock (_fanControlGate)
            {
                if (_activeRamp != run) return;
                long now = Environment.TickCount64;
                if (_disposed || _fanStopping || _fanWriteFailed || !_fanSnapshotsSubscribed ||
                    _runningFanProfile?.Curve != curve || now < _fanWriteSuspendUntil ||
                    curve.ContinueRamp(now) is not { } next)
                {
                    _activeRamp = null;
                    return;
                }
                try { WriteCurveDuty(next.CpuDuty, next.GpuDuty); }
                catch (Exception ex)
                {
                    AppLogger.Error($"Fan ramp failed: {ex.Message}");
                    FanWriteFailed();
                }
                if (!curve.IsRamping || _fanWriteFailed) { _activeRamp = null; return; }
            }
        }
    }

    /// <summary>Mode switch begins: hold fan writes for 300 ms so firmware and PreySense do not fight.</summary>
    internal void SuspendFanWritesForModeSwitch()
    {
        lock (_fanControlGate)
        {
            _activeRamp = null;
            _fanWriteSuspendUntil = Environment.TickCount64 + 300;
        }
    }

    private System.Collections.Generic.IReadOnlyDictionary<string, byte> GetCachedForegroundFanBindings()
    {
        var gate = System.Threading.LazyInitializer.EnsureInitialized(ref _foregroundBindingsGate);
        lock (gate)
        {
            return _foregroundFanBindingsCache ??= FanCurveStorage.LoadForegroundBindings();
        }
    }

    /// <summary>Saved per-process fan-curve bindings (exe name → operating mode).</summary>
    internal System.Collections.Generic.IReadOnlyDictionary<string, byte> GetForegroundFanBindings() =>
        GetCachedForegroundFanBindings();

    /// <summary>Persists per-process fan-curve bindings.</summary>
    internal void SaveForegroundFanBindings(System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<string, byte>> bindings)
    {
        FanCurveStorage.SaveForegroundBindings(bindings);
        InvalidateForegroundFanBindings();
    }

    internal void InvalidateForegroundFanBindings()
    {
        var gate = System.Threading.LazyInitializer.EnsureInitialized(ref _foregroundBindingsGate);
        lock (gate) _foregroundFanBindingsCache = null;
        // Never acquire the fan control lock while holding the bindings cache lock.
        UpdateFanDemand();
    }

    private byte ResolveForegroundFanProfile(byte mode)
    {
        var bindings = GetCachedForegroundFanBindings();
        return bindings.Count > 0 && _readForegroundProcess() is { } process &&
               bindings.TryGetValue(process, out byte bound) && ProfileManager.IsSupportedMode(bound)
            ? bound : mode;
    }

    // Runs before the shared poll. Auto and Max need this heartbeat, but no sensor reads.
    private void OnForegroundFanHeartbeat()
    {
        lock (_fanControlGate)
        {
            if (!_foregroundFanSubscribed || _disposed || _fanStopping || _fanWriteFailed ||
                _runningFanProfile == null || Environment.TickCount64 < _fanWriteSuspendUntil) return;
            byte profileMode = ResolveForegroundFanProfile(_runningFanProfileMode);
            if (profileMode == _fanBoundProfileMode) return;
            ActivateFanProfile(_runningFanProfileMode, profileMode);
        }
    }
    private void FanWriteFailed()
    {
        _activeRamp = null;
        _fanWriteFailed = true;
        UpdateFanDemand();
        _sentCpuFan = _sentGpuFan = null;
        _sentMaxFanMode = false;
        _dispatcher.InvokeAsync(() =>
        {
            DiagnosticMessage = "Fan update failed. Apply fan settings again to resume.";
            Services.InfoWindowService.ShowFailure("风扇写入失败", "设置已暂停，重新应用风扇设置可恢复");
        });
    }
    private void ReconcileFanModeAfterFailedSwitch(byte confirmedMode)
    {
        lock (_fanControlGate)
        {
            if (_disposed || _fanStopping || _fanWriteFailed || _runningFanProfile == null ||
                _runningFanProfileMode == confirmedMode) return;
            SuspendFanWritesForModeSwitch();
            ActivateFanProfile(confirmedMode, ResolveForegroundFanProfile(confirmedMode));
        }
    }

    private void RestoreFanMode()
    {
        lock (_fanControlGate)
        {
            if (_disposed || _fanStopping) return;
            if (!_hw.TryGetPowerMode(out byte mode))
            {
                ResetFanFollower();
                _fanWriteFailed = true;
                UpdateFanDemand();
                return;
            }
            ActivateFanProfile(mode, ResolveForegroundFanProfile(mode));
        }
    }

    // Called under _fanControlGate. A binding changes the fan profile, never the power mode.
    private void ActivateFanProfile(byte mode, byte profileMode)
    {
        ResetFanFollower();
        _runningFanProfile = FanCurveStorage.Load(profileMode);
        _runningFanProfileMode = mode;
        _fanBoundProfileMode = profileMode;
        _hw.InvalidateFanTargets();
        _fanModeSettlesAt = Environment.TickCount64 + 3000;
        UpdateFanDemand();
        if (!RequiresFanTemperatures) ProcessFanCurves(default);
    }

    private void ReleaseCustomFans()
    {
        lock (_fanControlGate)
        {
            _fanStopping = true;
            DisposeFanTelemetry();
            if (!_fanOverrideActive) return;
            try
            {
                _autoFanModeApplied = _hw.SetFanMode(0);
                if (_autoFanModeApplied) { _fanOverrideActive = _sentMaxFanMode = false; _sentCpuFan = _sentGpuFan = null; }
            }
            catch (Exception ex) { AppLogger.Log($"Could not return fans to Auto: {ex.Message}"); }
        }
    }
    public async Task ApplyFanProfileAsync()
    {
        await Task.Run(RestoreFanMode);
        lock (_fanControlGate)
        {
            if (_runningFanProfile == null || _fanWriteFailed)
                throw new InvalidOperationException("Fan settings could not be applied.");
        }
        DiagnosticMessage = "Fan settings saved; following the selected mode.";
        Services.InfoWindowService.ShowSuccess("风扇设置已应用", "将跟随当前性能模式生效");
    }
}



