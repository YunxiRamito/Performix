using System;
using System.Text.Json;
using PreySense.Core.Configuration;

namespace PreySense.Mode;

public enum FanControlMode { Auto = 0, Max = 1, Custom = 2, Curve = 3 }

public sealed class FanCurveProfile
{
    public const int StageCount = 12;
    public static bool ValidTemperatures(int cpu, int gpu) => cpu is > 0 and <= 125;
    public static int CoolingTemperature(int cpu, int gpu) => gpu is > 0 and <= 125 ? Math.Max(cpu, gpu) : cpu;

    public FanControlMode ControlMode { get; set; } = FanControlMode.Auto;
    public int RampUpSeconds { get; set; } = 2;
    public FanStage[] Stages { get; set; } = DefaultStages(1);

    /// <summary>Continuous (piecewise-linear) curve used when <see cref="ControlMode"/> is Curve.</summary>
    public ContinuousFanCurve Curve { get; set; } = new();

    /// <summary>Factory ZBJ-KQ EC 1.08 variant-0 stage tables (RPM targets, rise/fall °C).</summary>
    public static FanStage[] DefaultStages(byte mode) => mode switch
    {
        5 => Clone(Turbo),
        4 => Clone(Performance),
        0 or 6 => Clone(QuietEco),
        _ => Clone(Balanced)
    };

    public static FanCurveProfile CreateDefault(byte mode) => new()
    {
        ControlMode = FanControlMode.Auto,
        RampUpSeconds = 0,
        Stages = DefaultStages(mode)
    };

    public FanSchedulerSettings Scheduler { get; set; } = FanSchedulerSettings.Default;

    public FanCurveProfile Copy() => new()
    {
        ControlMode = ControlMode,
        RampUpSeconds = RampUpSeconds,
        Scheduler = Scheduler,
        Curve = Curve.Copy(),
        Stages = Clone(Stages)
    };

    public void Normalize()
    {
        RampUpSeconds = Math.Clamp(RampUpSeconds, 0, 5);
        if (!Enum.IsDefined(ControlMode)) ControlMode = FanControlMode.Auto;
        NormalizeScheduler();
        Curve.Normalize();
        Stages = NormalizeStages(Stages, 1);
    }

    public void Normalize(byte mode)
    {
        RampUpSeconds = Math.Clamp(RampUpSeconds, 0, 5);
        if (!Enum.IsDefined(ControlMode)) ControlMode = FanControlMode.Auto;
        NormalizeScheduler();
        Curve.Normalize();
        Stages = NormalizeStages(Stages, mode);
    }

    private void NormalizeScheduler() => Scheduler = Scheduler with
    {
        PredictiveLoadPercent = Math.Clamp(Scheduler.PredictiveLoadPercent, 0, 100),
        PredictiveLeadCelsius = Math.Clamp(Scheduler.PredictiveLeadCelsius, 0, 15),
        ClosedLoopTrimPercent = Math.Clamp(Scheduler.ClosedLoopTrimPercent, 0, 15)
    };

    private static FanStage[] NormalizeStages(FanStage[]? source, byte mode)
    {
        var result = DefaultStages(mode);
        if (source is not { Length: > 0 }) return result;
        for (int i = 0; i < StageCount && i < source.Length; i++)
        {
            result[i] = source[i]?.Copy() ?? result[i];
            result[i].Normalize();
        }
        // Compact storage ends at a terminal plateau. Never restore factory trips
        // into its omitted tail: a hand-edited shorter curve must stay terminal.
        if (source.Length < StageCount)
        {
            var terminal = result[source.Length - 1];
            terminal.CpuRiseC = terminal.GpuRiseC = FanStage.DisabledTripCelsius;
            terminal.Normalize();
            for (int i = source.Length; i < StageCount; i++) result[i] = terminal.Copy();
        }
        return result;
    }

    private static FanStage[] Clone(FanStage[] source)
    {
        var copy = new FanStage[source.Length];
        for (int i = 0; i < source.Length; i++) copy[i] = source[i].Copy();
        return copy;
    }

    private static FanStage S(int cpuRise, int cpuFall, int gpuRise, int gpuFall, int cpuRpm, int gpuRpm) => new()
    {
        CpuRiseC = cpuRise, CpuFallC = cpuFall, GpuRiseC = gpuRise, GpuFallC = gpuFall,
        CpuTargetRpm = cpuRpm, GpuTargetRpm = gpuRpm
    };

    // Quiet and Eco share the same EC table.
    private static readonly FanStage[] QuietEco =
    [
        S(57, 0, 57, 0, 0, 0),
        S(64, 40, 62, 40, 1800, 1850),
        S(70, 56, 66, 56, 1970, 1980),
        S(76, 65, 71, 61, 2150, 2150),
        S(81, 71, 75, 65, 2350, 2350),
        S(127, 77, 80, 70, 2550, 2550),
        S(127, 127, 127, 74, 2850, 2850),
        S(127, 127, 127, 127, 2850, 2850),
        S(127, 127, 127, 127, 2850, 2850),
        S(127, 127, 127, 127, 2850, 2850),
        S(127, 127, 127, 127, 2850, 2850),
        S(127, 127, 127, 127, 6400, 6400),
    ];

    private static readonly FanStage[] Balanced =
    [
        S(56, 0, 50, 0, 0, 0),
        S(65, 40, 56, 40, 1800, 1850),
        S(72, 55, 62, 51, 1970, 1980),
        S(78, 64, 68, 57, 2350, 2350),
        S(84, 71, 73, 63, 2550, 2550),
        S(89, 77, 77, 69, 3180, 3170),
        S(127, 83, 127, 74, 3600, 3600),
        S(127, 127, 127, 127, 3600, 3600),
        S(127, 127, 127, 127, 3600, 3600),
        S(127, 127, 127, 127, 3600, 3600),
        S(127, 127, 127, 127, 3600, 3600),
        S(127, 127, 127, 127, 6400, 6400),
    ];

    private static readonly FanStage[] Performance =
    [
        S(50, 0, 50, 0, 0, 0),
        S(54, 40, 56, 40, 1970, 1980),
        S(60, 51, 61, 51, 2350, 2350),
        S(65, 55, 66, 57, 2550, 2550),
        S(70, 61, 71, 62, 3180, 3170),
        S(75, 66, 76, 67, 3900, 3900),
        S(127, 71, 127, 72, 4350, 4350),
        S(127, 127, 127, 127, 4350, 4350),
        S(127, 127, 127, 127, 4350, 4350),
        S(127, 127, 127, 127, 4350, 4350),
        S(127, 127, 127, 127, 4350, 4350),
        S(127, 127, 127, 127, 6400, 6400),
    ];

    private static readonly FanStage[] Turbo =
    [
        S(55, 0, 52, 0, 0, 0),
        S(60, 40, 55, 40, 2150, 2150),
        S(65, 56, 58, 53, 2350, 2350),
        S(70, 61, 61, 56, 2550, 2550),
        S(74, 66, 64, 59, 3180, 3170),
        S(78, 71, 67, 62, 3950, 3900),
        S(95, 75, 86, 65, 4950, 4950),
        S(127, 85, 127, 78, 5500, 5500),
        S(127, 127, 127, 127, 5500, 5500),
        S(127, 127, 127, 127, 5500, 5500),
        S(127, 127, 127, 127, 5500, 5500),
        S(127, 127, 127, 127, 6400, 6400),
    ];
}

public static class FanCurveStorage
{
    private static PreySense.Core.Configuration.ModeFanCurveConfig GetModeFanConfig(
        PreySense.Core.Configuration.PreySenseConfig cfg, byte mode) => mode switch
    {
        0 => cfg.Fans.Quiet,
        6 => cfg.Fans.Eco,
        4 => cfg.Fans.Performance,
        5 => cfg.Fans.Turbo,
        _ => cfg.Fans.Balanced
    };

    public static FanCurveProfile Load(byte mode)
    {
        var profile = FanCurveProfile.CreateDefault(mode);
        try
        {
            var cfg = PreySense.Core.Configuration.ConfigurationService.Instance.GetCurrent();
            var fanMode = GetModeFanConfig(cfg, mode);
            profile.ControlMode = (FanControlMode)Math.Clamp(fanMode.ControlMode, 0, 3);
            profile.RampUpSeconds = Math.Clamp(fanMode.RampUpSeconds, 0, 5);
            profile.Scheduler = new FanSchedulerSettings(
                fanMode.SchedulerPredictiveEnabled,
                fanMode.SchedulerPredictiveLoadPercent,
                fanMode.SchedulerPredictiveLeadCelsius,
                fanMode.SchedulerClosedLoopEnabled,
                fanMode.SchedulerClosedLoopTrimPercent,
                ClosedLoopIntervalMs: 1000);
            profile.Curve = new ContinuousFanCurve
            {
                CpuCurve = GHelperCurveFrom(fanMode.CurveCpuTemps, fanMode.CurveCpuDuties, mode, isGpu: false),
                GpuCurve = GHelperCurveFrom(fanMode.CurveGpuTemps, fanMode.CurveGpuDuties, mode, isGpu: true),
                RampUpPercentPerSecond = fanMode.CurveRampUpPercentPerSecond,
                RampDownPercentPerSecond = fanMode.CurveRampDownPercentPerSecond,
                HysteresisCelsius = fanMode.CurveHysteresisCelsius
            };
            if (fanMode.Stages is { Length: > 0 } stages)
                profile.Stages = stages.Select(stage => stage?.ToFanStage() ?? new FanStage
                {
                    CpuRiseC = FanStage.DisabledTripCelsius,
                    GpuRiseC = FanStage.DisabledTripCelsius
                }).ToArray();
        }
        catch { }
        profile.Normalize(mode);
        return profile;
    }

    /// <summary>Builds an 8-point GHelper curve from stored arrays, falling back to the mode default.</summary>
    private static GHelperFanCurve GHelperCurveFrom(int[]? temps, int[]? duties, byte mode, bool isGpu)
    {
        var curve = GHelperFanCurve.Default(mode);
        if (isGpu)
        {
            if (temps is { Length: GHelperFanCurve.PointCount }) curve.GpuTemps = GHelperFanCurve.FixTemperatures(temps);
            if (duties is { Length: GHelperFanCurve.PointCount }) curve.GpuDuties = GHelperFanCurve.FixDuties(duties);
        }
        else
        {
            if (temps is { Length: GHelperFanCurve.PointCount }) curve.Temps = GHelperFanCurve.FixTemperatures(temps);
            if (duties is { Length: GHelperFanCurve.PointCount }) curve.Duties = GHelperFanCurve.FixDuties(duties);
        }
        return curve;
    }

    /// <summary>Reads the per-process fan-curve bindings (empty when none are saved).</summary>
    public static IReadOnlyDictionary<string, byte> LoadForegroundBindings()
    {
        var result = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var cfg = PreySense.Core.Configuration.ConfigurationService.Instance.GetCurrent();
            foreach (var binding in cfg.Fans.ForegroundBindings)
            {
                if (string.IsNullOrWhiteSpace(binding.Process)) continue;
                string name = Path.GetFileName(binding.Process.Trim());
                if (name.Length == 0) continue;
                result[name] = binding.Mode;
            }
        }
        catch { }
        return result;
    }

    /// <summary>Persists the per-process fan-curve bindings, replacing the stored list.</summary>
    public static void SaveForegroundBindings(IEnumerable<KeyValuePair<string, byte>> bindings)
    {
        var entries = NormalizeBindings(bindings);
        ConfigurationService.Instance.Update(cfg => cfg.Fans.ForegroundBindings = entries);
    }

    private static List<ForegroundFanBinding> NormalizeBindings(IEnumerable<KeyValuePair<string, byte>> bindings)
        => bindings
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Key))
            .Select(pair => new PreySense.Core.Configuration.ForegroundFanBinding
            {
                Process = Path.GetFileName(pair.Key.Trim()),
                Mode = pair.Value
            })
            .Where(entry => entry.Process.Length > 0)
            .GroupBy(entry => entry.Process, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Last())
            .ToList();

    public static FanControlMode DecodeControlMode(int? saved, bool legacyEnabled, bool legacyMax, int? legacyGlobalMode)
    {
        if (saved.HasValue)
            return saved.Value is >= 0 and <= 3 ? (FanControlMode)saved.Value : FanControlMode.Auto;
        if (legacyGlobalMode == 0 || !legacyEnabled) return FanControlMode.Auto;
        return legacyMax ? FanControlMode.Max : FanControlMode.Custom;
    }

    public static void Save(byte mode, FanCurveProfile profile)
        => ConfigurationService.Instance.Update(cfg => SetMode(cfg.Fans, mode, ToConfig(mode, profile)));

    private static void SetMode(FanConfig fans, byte mode, ModeFanCurveConfig value)
    {
        switch (mode)
        {
            case 0: fans.Quiet = value; break;
            case 6: fans.Eco = value; break;
            case 4: fans.Performance = value; break;
            case 5: fans.Turbo = value; break;
            case 1: fans.Balanced = value; break;
            default: throw new ArgumentOutOfRangeException(nameof(mode));
        }
    }

    // RestoreFanMode reads the saved configuration. Publish both parts together, then
    // release the configuration lock before talking to hardware. A concurrent edit by
    // MCP must survive a failed apply, as must updates to unrelated settings.
    public static async Task SaveAndApplyAsync(ConfigurationService service, byte mode,
        FanCurveProfile profile, IReadOnlyDictionary<string, byte>? bindings,
        Action invalidateBindings, Func<Task> apply)
    {
        var next = ToConfig(mode, profile);
        var nextBindings = bindings is null ? null : NormalizeBindings(bindings);
        ModeFanCurveConfig? previous = null;
        List<ForegroundFanBinding>? previousBindings = null;
        await Task.Run(() => service.Update(cfg =>
        {
            previous = GetModeFanConfig(cfg, mode);
            SetMode(cfg.Fans, mode, next);
            if (nextBindings is null) return;
            previousBindings = cfg.Fans.ForegroundBindings;
            cfg.Fans.ForegroundBindings = nextBindings;
        }));

        try
        {
            if (nextBindings is not null) invalidateBindings();
            await apply();
        }
        catch (Exception applyError)
        {
            try
            {
                await Task.Run(() => service.Update(cfg =>
                {
                    if (JsonSerializer.Serialize(GetModeFanConfig(cfg, mode)) == JsonSerializer.Serialize(next))
                        SetMode(cfg.Fans, mode, previous!);
                    if (nextBindings is not null &&
                        JsonSerializer.Serialize(cfg.Fans.ForegroundBindings) == JsonSerializer.Serialize(nextBindings))
                        cfg.Fans.ForegroundBindings = previousBindings!;
                }));
            }
            catch (Exception restoreError)
            {
                throw new AggregateException("Fan settings could not be restored.", applyError, restoreError);
            }
            finally
            {
                if (nextBindings is not null) invalidateBindings();
            }
            throw;
        }
    }

    private static ModeFanCurveConfig ToConfig(byte mode, FanCurveProfile profile)
    {
        var saved = profile.Copy();
        saved.Normalize(mode);
        var fanMode = new ModeFanCurveConfig();
        fanMode.ControlMode = (int)saved.ControlMode;
        fanMode.RampUpSeconds = saved.RampUpSeconds;
        fanMode.SchedulerPredictiveEnabled = saved.Scheduler.PredictiveEnabled;
        fanMode.SchedulerPredictiveLoadPercent = saved.Scheduler.PredictiveLoadPercent;
        fanMode.SchedulerPredictiveLeadCelsius = saved.Scheduler.PredictiveLeadCelsius;
        fanMode.SchedulerClosedLoopEnabled = saved.Scheduler.ClosedLoopEnabled;
        fanMode.SchedulerClosedLoopTrimPercent = saved.Scheduler.ClosedLoopTrimPercent;
        fanMode.CurveCpuTemps = (int[])saved.Curve.CpuCurve.Temps.Clone();
        fanMode.CurveCpuDuties = (int[])saved.Curve.CpuCurve.Duties.Clone();
        fanMode.CurveGpuTemps = (int[])saved.Curve.GpuCurve.GpuTemps.Clone();
        fanMode.CurveGpuDuties = (int[])saved.Curve.GpuCurve.GpuDuties.Clone();
        fanMode.CurveRampUpPercentPerSecond = saved.Curve.RampUpPercentPerSecond;
        fanMode.CurveRampDownPercentPerSecond = saved.Curve.RampDownPercentPerSecond;
        fanMode.CurveHysteresisCelsius = saved.Curve.HysteresisCelsius;
        fanMode.Stages = saved.Stages.Select(stage =>
            new PreySense.Core.Configuration.FanStageConfig(stage)).ToArray();
        return fanMode;
    }
}
