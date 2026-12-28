using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using PreySense.Core.Configuration;
using PreySense.Mode;

namespace PreySense.Frontend.ViewModels;

public partial class MainViewModel
{
    private static readonly string[] ModeNames = ["Quiet", "Eco", "Balanced", "Performance", "Turbo"];
    private bool _cpuScheduleManagedByApp;

    private static string ModeName(byte mode) => mode switch
    {
        0 => "Quiet",
        6 => "Eco",
        4 => "Performance",
        5 => "Turbo",
        _ => "Balanced"
    };

    private static int ModeToIndex(byte mode) => mode switch
    {
        0x06 => 0,
        0x00 => 1,
        0x04 => 3,
        0x05 => 4,
        _ => 2
    };

    private static ModeTuningConfig ModeTuningFor(TuningConfig tuning, byte mode) => mode switch
    {
        0 => tuning.Quiet,
        1 => tuning.Balanced,
        4 => tuning.Performance,
        5 => tuning.Turbo,
        6 => tuning.Eco,
        _ => tuning.Balanced
    };

    private TuningConfig ReadCpuScheduleTuning() =>
        (TuningConfigurationReader?.Invoke() ?? TuningStore.GetSnapshot()).Tuning;

    private static Dictionary<string, int> ToBaselineDictionary(CpuScheduling.CpuScheduleValues values) => new(StringComparer.Ordinal)
    {
        [CpuScheduling.MaxProcessorState.Key] = values.MaxProcessorState,
        [CpuScheduling.BoostMode.Key] = values.BoostMode,
        [CpuScheduling.Epp.Key] = values.Epp,
        [CpuScheduling.CoreParkingMin.Key] = values.CoreParkingMin,
        [CpuScheduling.CoreParkingMax.Key] = values.CoreParkingMax,
        ["PROCFREQMAX"] = values.MaxFrequencyMhz
    };

    private static CpuScheduling.CpuScheduleValues FromBaselineDictionary(
        IReadOnlyDictionary<string, int> baseline,
        CpuScheduling.CpuScheduleValues fallback)
    {
        int Get(string key, string altKey, int def) =>
            baseline.TryGetValue(key, out int v) ? v
            : baseline.TryGetValue(altKey, out int altV) ? altV
            : def;
        return CpuScheduling.CpuScheduleValues.Default(
            Get(CpuScheduling.MaxProcessorState.Key, nameof(CpuScheduling.CpuScheduleValues.MaxProcessorState), fallback.MaxProcessorState),
            Get(CpuScheduling.BoostMode.Key, nameof(CpuScheduling.CpuScheduleValues.BoostMode), fallback.BoostMode),
            Get(CpuScheduling.Epp.Key, nameof(CpuScheduling.CpuScheduleValues.Epp), fallback.Epp),
            Get(CpuScheduling.CoreParkingMin.Key, nameof(CpuScheduling.CpuScheduleValues.CoreParkingMin), fallback.CoreParkingMin),
            Get(CpuScheduling.CoreParkingMax.Key, nameof(CpuScheduling.CpuScheduleValues.CoreParkingMax), fallback.CoreParkingMax),
            Get("PROCFREQMAX", nameof(CpuScheduling.CpuScheduleValues.MaxFrequencyMhz), fallback.MaxFrequencyMhz));
    }

    private void SetCpuBoostModeThreadSafe(int boost)
    {
        int clamped = Math.Clamp(boost, 0, 6);
        if (_dispatcher is { } d && !d.CheckAccess())
            d.BeginInvoke(() => { if (!_disposed) CpuBoostMode = clamped; });
        else
            CpuBoostMode = clamped;
    }

    internal const string CpuScheduleReadError = "Could not read the active CPU power settings.";

    private static CpuScheduling.CpuScheduleConfig? WindowsSchedule() =>
        CpuScheduling.TryReadCurrent(out var ac, out var dc)
            ? new CpuScheduling.CpuScheduleConfig { Ac = ac, Dc = dc } : null;

    // A template is useful for previewing an inactive mode. When editing the
    // active scheme, preserve the actual values for any controls not shown.
    internal static CpuScheduling.CpuScheduleConfig? ResolveCpuSchedule(TuningConfig tuning,
        byte mode, byte active, Func<CpuScheduling.CpuScheduleConfig?> readCurrent, bool applyNow = false)
    {
        if (tuning.CpuSchedules.TryGetValue(ModeName(mode), out var saved) && saved is not null)
            return new CpuScheduling.CpuScheduleConfig { Ac = saved.Ac, Dc = saved.Dc };
        return mode == active || applyNow ? readCurrent() : CpuScheduling.CpuScheduleConfig.DefaultForMode(mode);
    }

    internal CpuScheduling.CpuScheduleConfig? CpuScheduleForEdit(byte mode, bool applyNow = false) =>
        ResolveCpuSchedule(ReadCpuScheduleTuning(), mode, ActivePowerMode, WindowsSchedule, applyNow);

    private bool TryCaptureCpuBaseline(out CpuScheduling.CpuScheduleConfig? baseline)
    {
        var tuning = ReadCpuScheduleTuning();
        baseline = null;
        if (tuning.CpuScheduleBaselineAc is { Count: > 0 } && tuning.CpuScheduleBaselineDc is { Count: > 0 })
            return true;
        baseline = WindowsSchedule();
        return baseline != null;
    }

    internal async Task<(bool Success, string Status)> SaveCpuScheduleEditAsync(byte mode,
        CpuScheduling.CpuScheduleConfig schedule, bool applyNow, bool editAc, bool editDc)
    {
        if (!TryCaptureCpuBaseline(out var baseline)) return (false, CpuScheduleReadError);
        string status = "Saved without applying to active Windows power scheme.";
        if (applyNow)
        {
            var result = await Task.Run(() => ApplyCpuScheduleConfig(schedule, $"mode {ModeName(mode)}", editAc, editDc));
            if (!result.Success) return result;
            status = result.Status;
        }
        // Never persist a rejected edit for replay on the next mode switch.
        PersistCpuSchedule(mode, schedule, baseline);
        return (true, status);
    }

    private void PersistCpuSchedule(byte mode, CpuScheduling.CpuScheduleConfig schedule,
        CpuScheduling.CpuScheduleConfig? baseline)
    {
        int boost = Math.Clamp(schedule.Ac.BoostMode, 0, 6);
        var toSave = new CpuScheduling.CpuScheduleConfig { Ac = schedule.Ac, Dc = schedule.Dc };

        TuningStore.Update(cfg =>
        {
            if (baseline != null)
            {
                if (cfg.Tuning.CpuScheduleBaselineAc is not { Count: > 0 })
                    cfg.Tuning.CpuScheduleBaselineAc = ToBaselineDictionary(baseline.Ac);
                if (cfg.Tuning.CpuScheduleBaselineDc is not { Count: > 0 })
                    cfg.Tuning.CpuScheduleBaselineDc = ToBaselineDictionary(baseline.Dc);
            }
            cfg.Tuning.CpuSchedules[ModeName(mode)] = toSave;
            var profile = ModeTuningFor(cfg.Tuning, mode);
            profile.CpuBoostMode = boost;
            profile.CpuBoost = boost > 0;
        });

        _cpuScheduleManagedByApp = true;
        SetCpuBoostForModeIndex(ModeToIndex(mode), boost);
        if (ActivePowerMode == mode) SetCpuBoostModeThreadSafe(boost);
    }

    private (bool Success, string Status) ApplyCpuScheduleConfig(CpuScheduling.CpuScheduleConfig schedule,
        string label, bool applyAc = true, bool applyDc = true)
    {
        bool ok = CpuScheduling.TryApply(schedule, applyAc, applyDc, out string status);
        if (ok) AppLogger.Log($"[CpuSchedule] {label} applied");
        else AppLogger.Error($"[CpuSchedule] {status}");
        return (ok, status);
    }

    private Task<(bool Success, string Status)> ApplyCpuScheduleConfigAsync(CpuScheduling.CpuScheduleConfig schedule, string label) =>
        Task.Run(() => ApplyCpuScheduleConfig(schedule, label));

    // Old profiles can lack one side or individual settings. Leave unrecorded
    // values alone instead of inventing Windows defaults for this machine.
    internal static CpuScheduling.CpuScheduleConfig RestoreCpuSchedule(TuningConfig tuning,
        CpuScheduling.CpuScheduleConfig current) => new()
    {
        Ac = tuning.CpuScheduleBaselineAc is { Count: > 0 } ac ? FromBaselineDictionary(ac, current.Ac) : current.Ac,
        Dc = tuning.CpuScheduleBaselineDc is { Count: > 0 } dc ? FromBaselineDictionary(dc, current.Dc) : current.Dc
    };

    internal async Task ApplyCpuSchedulingOrBoostForModeAsync(byte mode)
    {
        var tuning = ReadCpuScheduleTuning();
        if (tuning.CpuSchedules.TryGetValue(ModeName(mode), out var schedule) && schedule is not null)
        {
            SetCpuBoostModeThreadSafe(schedule.Ac.BoostMode);
            var result = await ApplyCpuScheduleConfigAsync(schedule, $"mode {ModeName(mode)}");
            if (!result.Success) DiagnosticMessage = result.Status;
            return;
        }
        if (_cpuScheduleManagedByApp || tuning.CpuSchedules.Count > 0)
        {
            var current = WindowsSchedule();
            if (current is null) { DiagnosticMessage = CpuScheduleReadError; return; }
            var baseline = RestoreCpuSchedule(tuning, current);
            SetCpuBoostModeThreadSafe(baseline.Ac.BoostMode);
            var result = await ApplyCpuScheduleConfigAsync(baseline, $"baseline for {ModeName(mode)}");
            if (!result.Success) DiagnosticMessage = result.Status;
            return;
        }
        // Legacy boost applies one value to both power sources. After a reset
        // no profile owns this setting, so keep the restored AC/DC distinction.
        if (ModeTuningFor(tuning, mode).EffectiveCpuBoostMode.HasValue &&
            !await ApplyCpuBoostForModeAsync(mode))
            DiagnosticMessage = "Mode selected, but CPU boost failed.";
    }

    internal bool ApplyCpuSchedulingOrBoostForMode(byte mode, out string? failure)
    {
        failure = null;
        var tuning = ReadCpuScheduleTuning();
        if (tuning.CpuSchedules.TryGetValue(ModeName(mode), out var schedule) && schedule is not null)
        {
            SetCpuBoostModeThreadSafe(schedule.Ac.BoostMode);
            var result = ApplyCpuScheduleConfig(schedule, $"mode {ModeName(mode)}");
            if (!result.Success) failure = result.Status;
            return result.Success;
        }
        if (_cpuScheduleManagedByApp || tuning.CpuSchedules.Count > 0)
        {
            var current = WindowsSchedule();
            if (current is null) { failure = CpuScheduleReadError; return false; }
            var baseline = RestoreCpuSchedule(tuning, current);
            SetCpuBoostModeThreadSafe(baseline.Ac.BoostMode);
            var result = ApplyCpuScheduleConfig(baseline, $"baseline for {ModeName(mode)}");
            if (!result.Success) failure = result.Status;
            return result.Success;
        }
        if (ModeTuningFor(tuning, mode).EffectiveCpuBoostMode.HasValue &&
            !ApplyCpuBoostForMode(mode))
        {
            failure = "CPU boost could not be applied by Windows";
            return false;
        }
        return true;
    }

    /// <summary>Restores recorded Windows values and clears saved schedules.</summary>
    internal async Task<(bool Success, string Status)> ResetCpuScheduleToWindowsDefaultsAsync()
    {
        var current = WindowsSchedule();
        if (current is null) return (false, CpuScheduleReadError);
        var defaults = RestoreCpuSchedule(ReadCpuScheduleTuning(), current);
        var result = await Task.Run(() =>
        {
            bool ok = CpuScheduling.TryApply(defaults, out string status);
            return (ok, status);
        });
        if (result.ok)
        {
            TuningStore.Update(cfg =>
            {
                foreach (string name in ModeNames) cfg.Tuning.CpuSchedules.Remove(name);
                cfg.Tuning.CpuScheduleBaselineAc = null;
                cfg.Tuning.CpuScheduleBaselineDc = null;
                foreach (var profile in new[] { cfg.Tuning.Eco, cfg.Tuning.Quiet, cfg.Tuning.Balanced, cfg.Tuning.Performance, cfg.Tuning.Turbo })
                {
                    profile.CpuBoostMode = null;
                    profile.CpuBoost = null;
                }
            });
            _cpuScheduleManagedByApp = false;
            int resetBoost = Math.Clamp(defaults.Ac.BoostMode, 0, 6);
            CustomEcoCpuBoost = CustomQuietCpuBoost = CustomBalancedCpuBoost = CustomPerfCpuBoost = CustomTurboCpuBoost = resetBoost;
            SetCpuBoostModeThreadSafe(resetBoost);
        }
        return (result.ok, result.status);
    }
}
