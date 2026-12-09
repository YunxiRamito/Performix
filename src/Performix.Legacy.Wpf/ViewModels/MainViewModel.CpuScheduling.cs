using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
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

    /// <summary>Saved CPU scheduling profile for a mode (falls back to the mode defaults).</summary>
    internal CpuScheduling.CpuScheduleConfig CpuScheduleForMode(byte mode)
    {
        var tuning = ReadCpuScheduleTuning();
        return tuning.CpuSchedules.TryGetValue(ModeName(mode), out var saved) && saved is not null
            ? new CpuScheduling.CpuScheduleConfig { Ac = saved.Ac, Dc = saved.Dc }
            : CpuScheduling.CpuScheduleConfig.DefaultForMode(mode);
    }

    internal void SaveCpuScheduleForMode(byte mode, CpuScheduling.CpuScheduleConfig schedule)
    {
        var tuning = ReadCpuScheduleTuning();
        CpuScheduling.CpuScheduleValues baseAc = default!;
        CpuScheduling.CpuScheduleValues baseDc = default!;
        bool capturedBaseline = (tuning.CpuScheduleBaselineAc is null || tuning.CpuScheduleBaselineDc is null)
            && CpuScheduling.TryReadCurrent(out baseAc, out baseDc);

        int boost = Math.Clamp(schedule.Ac.BoostMode, 0, 6);
        var toSave = new CpuScheduling.CpuScheduleConfig { Ac = schedule.Ac, Dc = schedule.Dc };

        TuningStore.Update(cfg =>
        {
            if (capturedBaseline)
            {
                cfg.Tuning.CpuScheduleBaselineAc ??= ToBaselineDictionary(baseAc);
                cfg.Tuning.CpuScheduleBaselineDc ??= ToBaselineDictionary(baseDc);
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

    /// <summary>
    /// Applies the mode's AC/DC SUB_PROCESSOR values to the current scheme. Only value indices of the
    /// active scheme change — the scheme itself is never created, deleted or replaced.
    /// </summary>
    internal Task<(bool Success, string Status)> ApplyCpuScheduleForModeAsync(byte mode) =>
        ApplyCpuScheduleConfigAsync(CpuScheduleForMode(mode), $"mode {ModeName(mode)}");

    private (bool Success, string Status) ApplyCpuScheduleConfig(CpuScheduling.CpuScheduleConfig schedule, string label)
    {
        bool ok = CpuScheduling.TryApply(schedule, out string status);
        if (ok) AppLogger.Log($"[CpuSchedule] {label} applied");
        else AppLogger.Error($"[CpuSchedule] {status}");
        return (ok, status);
    }

    private Task<(bool Success, string Status)> ApplyCpuScheduleConfigAsync(CpuScheduling.CpuScheduleConfig schedule, string label) =>
        Task.Run(() => ApplyCpuScheduleConfig(schedule, label));

    private CpuScheduling.CpuScheduleConfig BaselineOrDefaultScheduleForMode(byte mode)
    {
        var tuning = ReadCpuScheduleTuning();
        var modeDefaults = CpuScheduling.CpuScheduleConfig.DefaultForMode(mode);
        if (tuning.CpuScheduleBaselineAc is { Count: > 0 } acDict && tuning.CpuScheduleBaselineDc is { Count: > 0 } dcDict)
        {
            return new CpuScheduling.CpuScheduleConfig
            {
                Ac = FromBaselineDictionary(acDict, modeDefaults.Ac),
                Dc = FromBaselineDictionary(dcDict, modeDefaults.Dc)
            };
        }
        return modeDefaults;
    }

    internal async Task ApplyCpuSchedulingOrBoostForModeAsync(byte mode)
    {
        if (HasCpuSchedule(mode))
        {
            var schedule = CpuScheduleForMode(mode);
            SetCpuBoostModeThreadSafe(schedule.Ac.BoostMode);
            var result = await ApplyCpuScheduleConfigAsync(schedule, $"mode {ModeName(mode)}");
            if (!result.Success) DiagnosticMessage = result.Status;
            return;
        }
        if (HasAnyCpuSchedule())
        {
            var baseline = BaselineOrDefaultScheduleForMode(mode);
            SetCpuBoostModeThreadSafe(baseline.Ac.BoostMode);
            var result = await ApplyCpuScheduleConfigAsync(baseline, $"baseline for {ModeName(mode)}");
            if (!result.Success) DiagnosticMessage = result.Status;
            return;
        }
        if (!await ApplyCpuBoostForModeAsync(mode))
            DiagnosticMessage = "Mode selected, but CPU boost failed.";
    }

    internal bool ApplyCpuSchedulingOrBoostForMode(byte mode, out string? failure)
    {
        failure = null;
        if (HasCpuSchedule(mode))
        {
            var schedule = CpuScheduleForMode(mode);
            SetCpuBoostModeThreadSafe(schedule.Ac.BoostMode);
            var result = ApplyCpuScheduleConfig(schedule, $"mode {ModeName(mode)}");
            if (!result.Success) failure = result.Status;
            return result.Success;
        }
        if (HasAnyCpuSchedule())
        {
            var baseline = BaselineOrDefaultScheduleForMode(mode);
            SetCpuBoostModeThreadSafe(baseline.Ac.BoostMode);
            var result = ApplyCpuScheduleConfig(baseline, $"baseline for {ModeName(mode)}");
            if (!result.Success) failure = result.Status;
            return result.Success;
        }
        if (!ApplyCpuBoostForMode(mode))
        {
            failure = "CPU boost could not be applied by Windows";
            return false;
        }
        return true;
    }

    /// <summary>Restores Windows defaults for the settings this page owns and clears saved schedules.</summary>
    internal async Task<(bool Success, string Status)> ResetCpuScheduleToWindowsDefaultsAsync()
    {
        const int windowsMaxState = 100, windowsBoost = 1, windowsEpp = 0, windowsCores = 100, windowsMaxFreq = 0;
        var fallbackValues = CpuScheduling.CpuScheduleValues.Default(
            windowsMaxState, windowsBoost, windowsEpp, windowsCores, windowsCores, windowsMaxFreq);
        var tuning = ReadCpuScheduleTuning();
        var defaults = new CpuScheduling.CpuScheduleConfig
        {
            Ac = tuning.CpuScheduleBaselineAc is { Count: > 0 } acDict
                ? FromBaselineDictionary(acDict, fallbackValues)
                : fallbackValues,
            Dc = tuning.CpuScheduleBaselineDc is { Count: > 0 } dcDict
                ? FromBaselineDictionary(dcDict, fallbackValues)
                : fallbackValues
        };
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

    /// <summary>True when the mode has an explicitly saved CPU schedule (switching modes applies it).</summary>
    private bool HasCpuSchedule(byte mode) =>
        ReadCpuScheduleTuning().CpuSchedules.ContainsKey(ModeName(mode));

    private bool HasAnyCpuSchedule() =>
        _cpuScheduleManagedByApp || ReadCpuScheduleTuning().CpuSchedules.Count > 0;
}
