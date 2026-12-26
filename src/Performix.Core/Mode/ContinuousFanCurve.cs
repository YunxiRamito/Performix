using System;

namespace PreySense.Mode;

/// <summary>One (temperature °C, duty %) point of a continuous fan curve.</summary>
public readonly record struct FanCurvePoint(int TempC, int DutyPercent);

/// <summary>
/// Continuous fan curve: GHelper-compatible 8-point table (see <see cref="GHelperFanCurve"/>),
/// software piecewise-linear interpolation, asymmetric slew-rate limiting (fast rise, slow fall)
/// and a temperature hysteresis band. Pure logic, no hardware.
/// </summary>
public sealed class ContinuousFanCurve
{
    public GHelperFanCurve CpuCurve { get; set; } = GHelperFanCurve.Default(1);
    public GHelperFanCurve GpuCurve { get; set; } = GHelperFanCurve.Default(1);

    /// <summary>Duty may rise at most this many percent per second (1..50).</summary>
    public int RampUpPercentPerSecond { get; set; } = 8;

    /// <summary>Duty may fall at most this many percent per second (slow fall-back, 1..50).</summary>
    public int RampDownPercentPerSecond { get; set; } = 4;

    /// <summary>Temperature must move at least this many °C before the target is re-evaluated.</summary>
    public int HysteresisCelsius { get; set; } = 2;

    // Fractional duty is retained between samples. Round only at the EC boundary.
    private double? _cpuDuty;
    private double? _gpuDuty;
    private int? _cpuTarget;
    private int? _gpuTarget;
    private int? _lastCpuTemp;
    private int? _lastGpuTemp;
    private long? _lastMs;
    private long _lastTrimMs;
    private int _cpuTrim;
    private int _gpuTrim;
    private (int Cpu, int Gpu)? _pending;
    private double _cpuVelocity, _gpuVelocity;
    private long _sampleMs;
    public const int RampTickMs = 250;
    public bool IsRamping => _pending.HasValue;

    public void Reset()
    {
        _cpuDuty = _gpuDuty = null;
        _cpuTarget = _gpuTarget = null;
        _lastCpuTemp = _lastGpuTemp = null;
        _cpuTrim = _gpuTrim = 0;
        _lastTrimMs = 0;
        _lastMs = null;
        _pending = null;
        _cpuVelocity = _gpuVelocity = 0;
    }

    /// <summary>Carry over the last successful commands, never the old profile's targets or trim.</summary>
    public void StartFrom(int cpuDuty, int gpuDuty, long nowMs)
    {
        Reset();
        _cpuDuty = Math.Clamp(cpuDuty, 0, 100);
        _gpuDuty = Math.Clamp(gpuDuty, 0, 100);
        _lastMs = _lastTrimMs = nowMs;
    }

    public ContinuousFanCurve Copy() => new()
    {
        CpuCurve = CpuCurve.Copy(),
        GpuCurve = GpuCurve.Copy(),
        RampUpPercentPerSecond = RampUpPercentPerSecond,
        RampDownPercentPerSecond = RampDownPercentPerSecond,
        HysteresisCelsius = HysteresisCelsius
    };

    public void Normalize()
    {
        CpuCurve.Normalize();
        GpuCurve.Normalize();
        RampUpPercentPerSecond = Math.Clamp(RampUpPercentPerSecond, 1, 50);
        RampDownPercentPerSecond = Math.Clamp(RampDownPercentPerSecond, 1, 50);
        HysteresisCelsius = Math.Clamp(HysteresisCelsius, 0, 5);
    }

    /// <summary>Piecewise-linear interpolation over the 8 GHelper points; clamps to the ends.</summary>
    public static int Interpolate(GHelperFanCurve curve, int temperature, bool gpu = false) =>
        curve.Interpolate(temperature, gpu);

    /// <summary>Evaluation with hysteresis + asymmetric slew limiting. Call once per telemetry tick.</summary>
    public (int CpuDuty, int GpuDuty) Evaluate(int cpuTemp, int gpuTemp, long nowMs,
        int? cpuRpm = null, int? gpuRpm = null, bool closedLoopEnabled = false, int closedLoopTrimPercent = 15)
    {
        var target = Targets(cpuTemp, gpuTemp, nowMs, cpuRpm, gpuRpm, closedLoopEnabled, closedLoopTrimPercent);
        return Advance(target, nowMs, interpolate: false);
    }

    private (int Cpu, int Gpu) Targets(int cpuTemp, int gpuTemp, long nowMs,
        int? cpuRpm, int? gpuRpm, bool closedLoopEnabled, int closedLoopTrimPercent)
    {
        int targetCpu = UpdateTarget(ref _cpuTarget, ref _lastCpuTemp, cpuTemp, CpuCurve, gpu: false);
        int targetGpu = gpuTemp > 0
            ? UpdateTarget(ref _gpuTarget, ref _lastGpuTemp, gpuTemp, GpuCurve, gpu: true)
            : 0;

        // Same closed-loop rule as the staged scheduler: ±trim %, at most once per second, open
        // loop when RPM is unavailable.
        if (closedLoopEnabled && _lastMs.HasValue && nowMs - _lastTrimMs >= 1000)
        {
            int maxTrim = Math.Clamp(closedLoopTrimPercent, 0, 15);
            if (cpuRpm is int cr && cr > 0)
            {
                int step = Math.Clamp(ToDuty(_cpuDuty ?? targetCpu) - FanRpmCalibration.RpmToDuty(cr), -maxTrim, maxTrim);
                _cpuTrim = Math.Clamp(_cpuTrim + step, -maxTrim, maxTrim);
            }
            else _cpuTrim = 0;
            if (gpuRpm is int gr && gr > 0)
            {
                int step = Math.Clamp(ToDuty(_gpuDuty ?? targetGpu) - FanRpmCalibration.RpmToDuty(gr), -maxTrim, maxTrim);
                _gpuTrim = Math.Clamp(_gpuTrim + step, -maxTrim, maxTrim);
            }
            else _gpuTrim = 0;
            _lastTrimMs = nowMs;
        }
        else if (!closedLoopEnabled) _cpuTrim = _gpuTrim = 0;

        // Trim changes the target, so it cannot bypass ramp limits.
        return (Math.Clamp(targetCpu + _cpuTrim, 0, 100), Math.Clamp(targetGpu + _gpuTrim, 0, 100));
    }

    private (int CpuDuty, int GpuDuty) Advance((int Cpu, int Gpu) target, long nowMs, bool interpolate)
    {
        double seconds = _lastMs is long last ? Math.Clamp((nowMs - last) / 1000.0, 0, 1.5) : 0;
        // Bound catch-up after a late sample or a slow EC call, even at high configured rates.
        _cpuDuty = Step(_cpuDuty, target.Cpu, seconds, interpolate, ref _cpuVelocity);
        _gpuDuty = Step(_gpuDuty, target.Gpu, seconds, interpolate, ref _gpuVelocity);
        _pending = interpolate && (_cpuDuty != target.Cpu || _gpuDuty != target.Gpu) ? target : null;
        _lastMs = nowMs;
        return (ToDuty(_cpuDuty.Value), ToDuty(_gpuDuty.Value));
    }

    /// <summary>Interpolate between sensor samples. Never reuse stale temperatures or repeat RPM feedback.</summary>
    public (int CpuDuty, int GpuDuty)? ContinueRamp(long nowMs)
    {
        if (_pending is not { } target || nowMs - _sampleMs >= 3000)
        {
            _pending = null;
            _cpuVelocity = _gpuVelocity = 0;
            return null;
        }
        return Advance(target, nowMs, interpolate: true);
    }

    /// <summary>Apply firmware-facing safety overrides and ramp back from the actual boosted duty.</summary>
    public (int CpuDuty, int GpuDuty) EvaluateForControl(int cpuTemp, int gpuTemp, long nowMs,
        int? cpuRpm, int? gpuRpm, FanSchedulerSettings scheduler)
    {
        if (cpuTemp >= FanScheduler.CpuSafetyCelsius || gpuTemp >= FanScheduler.GpuSafetyCelsius)
        {
            StartFrom(100, 100, nowMs);
            return (100, 100);
        }

        _sampleMs = nowMs;
        var target = Targets(cpuTemp, gpuTemp, nowMs, cpuRpm, gpuRpm, scheduler.ClosedLoopEnabled, scheduler.ClosedLoopTrimPercent);
        if (cpuTemp >= FanScheduler.HighTempFloorCelsius)
        {
            target.Cpu = Math.Max(target.Cpu, FanScheduler.HighTempMinDutyPercent);
            _cpuDuty = Math.Max(_cpuDuty ?? target.Cpu, FanScheduler.HighTempMinDutyPercent);
        }
        if (gpuTemp >= FanScheduler.HighTempFloorCelsius)
        {
            target.Gpu = Math.Max(target.Gpu, FanScheduler.HighTempMinDutyPercent);
            _gpuDuty = Math.Max(_gpuDuty ?? target.Gpu, FanScheduler.HighTempMinDutyPercent);
        }
        return Advance(target, nowMs, interpolate: true);
    }

    private static int ToDuty(double duty) => (int)Math.Round(duty, MidpointRounding.AwayFromZero);

    private int UpdateTarget(ref int? target, ref int? lastTemp, int temp, GHelperFanCurve curve, bool gpu)
    {
        // Hysteresis: only recompute after the sensor moves by the configured band.
        if (target is null || lastTemp is null || Math.Abs(temp - lastTemp.Value) >= Math.Max(1, HysteresisCelsius))
        {
            lastTemp = temp;
            target = curve.Interpolate(temp, gpu);
        }
        return target.Value;
    }

    private double Step(double? current, int target, double seconds, bool interpolate, ref double velocity)
    {
        if (current is not double duty || ToDuty(duty) == target)
        {
            velocity = 0;
            return target;
        }
        double delta = target - duty;
        double rate = Math.Clamp(delta > 0 ? RampUpPercentPerSecond : RampDownPercentPerSecond, 1, 50);
        if (!interpolate) return duty + Math.Clamp(delta, -rate * seconds, rate * seconds);

        // S-shaped response to a step. Accelerate from rest, cruise at the user's limit,
        // then taper speed with remaining distance. A moving target in the same direction
        // retains velocity; a reversal never continues driving away from the new target.
        double dt = Math.Min(seconds, 0.5);
        if (delta * velocity < 0) velocity = 0;
        double accelerated = Math.Min(rate, Math.Abs(velocity) + rate * dt / 1.5);
        double speed = Math.Min(accelerated, Math.Abs(delta) / 0.85);
        velocity = Math.CopySign(speed, delta);
        double next = duty + Math.Clamp(velocity * dt, -4, 4);
        if (ToDuty(next) != target) return next;
        velocity = 0;
        return target;
    }
}

