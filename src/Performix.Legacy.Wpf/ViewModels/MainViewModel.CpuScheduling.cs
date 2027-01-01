using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using PreySense.Core.Configuration;
using PreySense.Mode;

namespace PreySense.Frontend.ViewModels;

public partial class MainViewModel
{
    private static readonly string[] ModeNames = ["Quiet", "Eco", "Balanced", "Performance", "Turbo"];
    private string _windowsPowerPlanStatus = string.Empty;
    public string WindowsPowerPlanStatus
    {
        get => _windowsPowerPlanStatus;
        private set => SetProperty(ref _windowsPowerPlanStatus, value);
    }

    // Whole-plan substitution keeps tests and hardware previews away from PowrProf writes.
    internal Func<byte, (bool Success, string Error)>? PowerPlanTestExecutor { get; set; }

    private void SetPowerPlanStatus(string message)
    {
        if (_dispatcher is { } d && !d.CheckAccess())
            d.BeginInvoke(() => { if (!_disposed) WindowsPowerPlanStatus = message; });
        else
            WindowsPowerPlanStatus = message;
    }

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
    internal const string LegacyBackupRetained = "Schedules cleared. An older backup had no confirmed power plan and was kept without applying it.";

    private static CpuScheduling.CpuScheduleConfig? WindowsSchedule() =>
        WindowsSchedule(null);

    private static CpuScheduling.CpuScheduleConfig? WindowsSchedule(Guid? expectedScheme) =>
        CpuScheduling.TryReadCurrent(expectedScheme, out var ac, out var dc)
            ? new CpuScheduling.CpuScheduleConfig { Ac = ac, Dc = dc } : null;

    // A template is useful for previewing an inactive mode. When editing the
    // active scheme, preserve the actual values for any controls not shown.
    internal static CpuScheduling.CpuScheduleConfig? ResolveCpuSchedule(TuningConfig tuning,
        byte mode, byte active, Func<CpuScheduling.CpuScheduleConfig?> readCurrent, bool applyNow = false)
    {
        tuning.CpuSchedules.TryGetValue(ModeName(mode), out var saved);
        if (saved is { ApplyAc: true, ApplyDc: true })
            return new CpuScheduling.CpuScheduleConfig { Ac = saved.Ac, Dc = saved.Dc };
        var live = mode == active || applyNow ? readCurrent() : CpuScheduling.CpuScheduleConfig.DefaultForMode(mode);
        if (live is null || saved is null) return live;
        return new CpuScheduling.CpuScheduleConfig
        {
            Ac = saved.ApplyAc ? saved.Ac : live.Ac,
            Dc = saved.ApplyDc ? saved.Dc : live.Dc,
            ApplyAc = saved.ApplyAc, ApplyDc = saved.ApplyDc
        };
    }

    internal CpuScheduling.CpuScheduleConfig? CpuScheduleForEdit(byte mode, bool applyNow = false)
    {
        var tuning = ReadCpuScheduleTuning();
        if (_hw is not Services.ProductionHardwareService || PowerPlanTestExecutor != null)
            return ResolveCpuSchedule(tuning, mode, ActivePowerMode, WindowsSchedule, applyNow);
        // Even a partial edit of an inactive profile should start with that plan's
        // own values. Reading it by GUID does not change the active power plan.
        return ResolveCpuSchedule(tuning, mode, ActivePowerMode, () =>
        {
            if (!ModePowerPlans.TryResolve(mode, out var id, out _)) return null;
            if (applyNow && ModePowerPlans.ActiveScheme() != id) return null;
            return CpuScheduling.ReadScheme(id);
        }, applyNow: true);
    }

    internal int? PlanMinimum(byte mode, bool ac) =>
        _hw is Services.ProductionHardwareService && PowerPlanTestExecutor is null &&
        ModePowerPlans.TryResolve(mode, out var id, out _) ? CpuScheduling.ReadMinimum(id, ac) : null;

    private const string WrongPlan = "Switch to this mode and its Windows power plan before applying CPU settings.";
    private const string UpperLimitConflict = "Performance and Beast require a maximum processor state of 100% when plugged in.";
    private const string PreviewBlocked = "CPU power changes are unavailable in the hardware preview.";

    // A shared plan has just one original snapshot, even when two modes override
    // it differently. Save it before the first write so a failed save cannot
    // leave the user with changes but no recovery point.
    private void RecordOriginal(Guid scheme, CpuScheduling.CpuScheduleConfig current)
    {
        if (ReadCpuScheduleTuning().CpuScheduleBaselines?.ContainsKey(scheme) == true) return;
        TuningStore.Update(cfg =>
        {
            cfg.Tuning.CpuScheduleBaselines ??= new();
            cfg.Tuning.CpuScheduleBaselines.TryAdd(scheme, current);
        });
    }

    internal static string? ValidateScheduleTarget(byte mode, byte active, bool applyNow, bool editAc,
        CpuScheduling.CpuScheduleConfig schedule)
    {
        if (ModePowerPlans.LabelKey(mode).Length == 0 || (applyNow && active != mode)) return WrongPlan;
        if (editAc && mode is 4 or 5 && schedule.Ac.MaxProcessorState != 100) return UpperLimitConflict;
        return null;
    }

    internal async Task<(bool Success, string Status)> SaveCpuScheduleEditAsync(byte mode,
        CpuScheduling.CpuScheduleConfig schedule, bool applyNow, bool editAc, bool editDc)
    {
        if (!await TryEnterModeSwitchGateAsync()) return (false, WrongPlan);
        try
        {
            if (ValidateScheduleTarget(mode, ActivePowerMode, applyNow, editAc, schedule) is { } issue)
                return (false, issue);
            if (applyNow)
            {
                if (_hw is not Services.ProductionHardwareService) return (false, PreviewBlocked);
                var result = await Task.Run(() =>
                {
                    if (!ModePowerPlans.TryResolve(mode, out var id, out _) || ModePowerPlans.ActiveScheme() != id)
                        return (false, WrongPlan);
                    if (WindowsSchedule(id) is not { } before) return (false, CpuScheduleReadError);
                    RecordOriginal(id, before);
                    bool ok = CpuScheduling.TryApplyToScheme(id, schedule, editAc, editDc, out string message);
                    return (ok, message);
                });
                if (!result.Item1) return result;
            }
            // Saving an inactive profile must not capture the currently active plan.
            PersistCpuSchedule(mode, schedule, editAc, editDc);
            return (true, applyNow ? "CPU scheduling applied." : "Saved without applying to active Windows power scheme.");
        }
        catch (Exception ex)
        {
            AppLogger.Error($"[CpuSchedule] save failed: {ex.Message}");
            return (false, "Could not save the CPU schedule.");
        }
        finally { ExitModeSwitchGate(); }
    }

    internal static CpuScheduling.CpuScheduleConfig MergeScheduleEdit(
        CpuScheduling.CpuScheduleConfig? previous, CpuScheduling.CpuScheduleConfig edit, bool editAc, bool editDc) =>
        new()
        {
            Ac = !editAc && previous?.ApplyAc == true ? previous.Ac : edit.Ac,
            Dc = !editDc && previous?.ApplyDc == true ? previous.Dc : edit.Dc,
            ApplyAc = editAc || previous?.ApplyAc == true,
            ApplyDc = editDc || previous?.ApplyDc == true
        };

    private void PersistCpuSchedule(byte mode, CpuScheduling.CpuScheduleConfig schedule, bool editAc, bool editDc)
    {
        int boost = Math.Clamp(schedule.Ac.BoostMode, 0, 6);
        TuningStore.Update(cfg =>
        {
            string key = ModeName(mode);
            cfg.Tuning.CpuSchedules.TryGetValue(key, out var previous);
            cfg.Tuning.CpuSchedules[key] = MergeScheduleEdit(previous, schedule, editAc, editDc);
            if (!editAc) return;
            var profile = ModeTuningFor(cfg.Tuning, mode);
            profile.CpuBoostMode = boost;
            profile.CpuBoost = boost > 0;
        });
        if (!editAc) return;
        SetCpuBoostForModeIndex(ModeToIndex(mode), boost);
        if (ActivePowerMode == mode) SetCpuBoostModeThreadSafe(boost);
    }

    // Old profiles only stored one untagged AC/DC pair. It may be migrated only
    // while still on the old plan, once its currently applied schedule proves a
    // match. Never copy an untagged pair to the destination of a mode switch.
    internal static CpuScheduling.CpuScheduleConfig RestoreCpuSchedule(TuningConfig tuning,
        CpuScheduling.CpuScheduleConfig current) => new()
    {
        Ac = tuning.CpuScheduleBaselineAc is { Count: > 0 } ac ? FromBaselineDictionary(ac, current.Ac) : current.Ac,
        Dc = tuning.CpuScheduleBaselineDc is { Count: > 0 } dc ? FromBaselineDictionary(dc, current.Dc) : current.Dc
    };

    internal static bool CanMigrateCpuBaseline(TuningConfig tuning, CpuScheduling.CpuScheduleConfig current) =>
        tuning.CpuScheduleBaselines is not { Count: > 0 } &&
        (tuning.CpuScheduleBaselineAc is { Count: > 0 } || tuning.CpuScheduleBaselineDc is { Count: > 0 }) &&
        tuning.CpuSchedules.Values.Any(saved => saved is { ApplyAc: true, ApplyDc: true } &&
            saved.Ac == current.Ac && saved.Dc == current.Dc);

    internal static bool HasUntaggedBackup(TuningConfig tuning) =>
        tuning.CpuScheduleBaselineAc is { Count: > 0 } || tuning.CpuScheduleBaselineDc is { Count: > 0 };

    private void MigrateCpuBaseline(TuningConfig tuning)
    {
        if (tuning.CpuScheduleBaselines is { Count: > 0 } ||
            !HasUntaggedBackup(tuning) ||
            ModePowerPlans.ActiveScheme() is not Guid id || WindowsSchedule(id) is not { } current ||
            !CanMigrateCpuBaseline(tuning, current) || !ModePowerPlans.IsUniqueSchedule(id, current)) return;
        var original = RestoreCpuSchedule(tuning, current);
        if (CpuScheduling.ReadMinimum(id, true) is not int minAc || original.Ac.MaxProcessorState < minAc ||
            CpuScheduling.ReadMinimum(id, false) is not int minDc || original.Dc.MaxProcessorState < minDc) return;
        TuningStore.Update(cfg =>
        {
            if (!CanMigrateCpuBaseline(cfg.Tuning, current)) return;
            cfg.Tuning.CpuScheduleBaselines ??= new();
            cfg.Tuning.CpuScheduleBaselines[id] = RestoreCpuSchedule(cfg.Tuning, current);
            cfg.Tuning.CpuScheduleBaselineAc = cfg.Tuning.CpuScheduleBaselineDc = null;
        });
    }

    // Selecting an untouched profile should simply select its Windows plan.
    // Only Performance and Beast share a plan, so only those siblings need to
    // clear each other's overrides when one of them has no saved CPU settings.
    internal static CpuScheduling.CpuScheduleConfig? ScheduleForPlan(TuningConfig tuning, byte mode, Guid id,
        CpuScheduling.CpuScheduleConfig? current = null)
    {
        tuning.CpuSchedules.TryGetValue(ModeName(mode), out var saved);
        if (saved is { ApplyAc: true, ApplyDc: true }) return saved;
        CpuScheduling.CpuScheduleConfig? sibling = null, baseline = null;
        bool siblingBoost = false;
        if (mode is 4 or 5 && tuning.CpuScheduleBaselines?.TryGetValue(id, out baseline) == true)
        {
            byte other = mode == 4 ? (byte)5 : (byte)4;
            tuning.CpuSchedules.TryGetValue(ModeName(other), out sibling);
            siblingBoost = sibling is null && ModeTuningFor(tuning, other).EffectiveCpuBoostMode.HasValue;
        }
        var boost = saved is null ? ModeTuningFor(tuning, mode).EffectiveCpuBoostMode : null;
        bool restoreAc = sibling?.ApplyAc == true || siblingBoost;
        bool restoreDc = sibling?.ApplyDc == true || siblingBoost;
        if (saved == null && !restoreAc && !restoreDc && boost == null) return null;
        var ac = saved?.ApplyAc == true ? saved.Ac : restoreAc ? baseline?.Ac : current?.Ac;
        var dc = saved?.ApplyDc == true ? saved.Dc : restoreDc ? baseline?.Dc : current?.Dc;
        if (ac is null || dc is null) return null;
        return new CpuScheduling.CpuScheduleConfig
        {
            Ac = boost.HasValue ? ac with { BoostMode = boost.Value } : ac,
            Dc = boost.HasValue ? dc with { BoostMode = boost.Value } : dc,
            ApplyAc = saved?.ApplyAc == true || restoreAc || boost.HasValue,
            ApplyDc = saved?.ApplyDc == true || restoreDc || boost.HasValue
        };
    }

    internal async Task<bool> ApplyCpuSchedulingOrBoostForModeAsync(byte mode)
    {
        var failure = await Task.Run(() => ApplyCpuSchedulingOrBoostForMode(mode, out var error) ? null : error);
        if (failure is null) return true;
        DiagnosticMessage = failure;
        return false;
    }

    internal bool ApplyCpuSchedulingOrBoostForMode(byte mode, out string? failure)
    {
        failure = null;
        try
        {
            if (PowerPlanTestExecutor is { } run)
            {
                var simulated = run(mode);
                if (!simulated.Success) failure = simulated.Error;
            }
            else if (_hw is Services.ProductionHardwareService)
            {
                var tuning = ReadCpuScheduleTuning();
                MigrateCpuBaseline(tuning);
                if (!ModePowerPlans.TryActivate(mode, out var scheme, out string reason))
                {
                    AppLogger.Error($"[PowerPlan] mode {mode}: {reason}");
                    failure = Services.LocalizationService.Format(
                        "Could not activate {0}. CPU settings were left unchanged.",
                        Services.LocalizationService.Translate(ModePowerPlans.LabelKey(mode)));
                }
                else
                {
                    AppLogger.Log($"[PowerPlan] mode {mode} verified {scheme}");
                    failure = ApplyPlanSchedule(mode, scheme, ReadCpuScheduleTuning());
                }
            }
            else if (CpuBoostExecutor is { } boost &&
                     ModeTuningFor(ReadCpuScheduleTuning(), mode).EffectiveCpuBoostMode is int value && !boost(value))
            {
                failure = "CPU boost could not be applied by Windows";
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error($"[PowerPlan] mode {mode}: {ex.Message}");
            failure = "Could not apply the Windows power plan or CPU schedule.";
        }
        SetPowerPlanStatus(Services.LocalizationService.Translate(failure ?? string.Empty));
        return failure is null;
    }

    private string? ApplyPlanSchedule(byte mode, Guid scheme, TuningConfig tuning)
    {
        if (!tuning.CpuSchedules.ContainsKey(ModeName(mode)) &&
            !ModeTuningFor(tuning, mode).EffectiveCpuBoostMode.HasValue &&
            !(mode is 4 or 5 && tuning.CpuScheduleBaselines?.ContainsKey(scheme) == true)) return null;
        if (WindowsSchedule(scheme) is not { } current) return CpuScheduleReadError;
        var schedule = ScheduleForPlan(tuning, mode, scheme, current);
        if (schedule is null || (!schedule.ApplyAc && !schedule.ApplyDc)) return null;
        if (ValidateScheduleTarget(mode, mode, true, schedule.ApplyAc, schedule) is { } issue) return issue;
        RecordOriginal(scheme, current);
        if (!CpuScheduling.TryApplyToScheme(scheme, schedule, schedule.ApplyAc, schedule.ApplyDc, out var status))
        {
            AppLogger.Error($"[CpuSchedule] {status}");
            return "Windows selected the power plan but could not apply its CPU schedule.";
        }
        SetCpuBoostModeThreadSafe(schedule.Ac.BoostMode);
        return null;
    }

    /// <summary>Restore each recorded scheme without activating inactive plans.</summary>
    internal async Task<(bool Success, string Status)> ResetCpuScheduleToWindowsDefaultsAsync()
    {
        if (_hw is not Services.ProductionHardwareService) return (false, PreviewBlocked);
        if (!await TryEnterModeSwitchGateAsync()) return (false, WrongPlan);
        try
        {
            var result = await Task.Run(() =>
            {
                MigrateCpuBaseline(ReadCpuScheduleTuning());
                var tuning = ReadCpuScheduleTuning();
                var snapshots = tuning.CpuScheduleBaselines ?? new();
                bool ok = CpuScheduling.TryRestoreSchemes(snapshots, out string status);
                if (ok && HasUntaggedBackup(tuning)) status = LegacyBackupRetained;
                return (ok, status);
            });
            if (!result.ok) return result;
            TuningStore.Update(cfg =>
            {
                foreach (string name in ModeNames) cfg.Tuning.CpuSchedules.Remove(name);
                cfg.Tuning.CpuScheduleBaselines?.Clear();
                // Only a successful migration can consume an untagged backup.
                foreach (var profile in new[] { cfg.Tuning.Eco, cfg.Tuning.Quiet, cfg.Tuning.Balanced, cfg.Tuning.Performance, cfg.Tuning.Turbo })
                {
                    profile.CpuBoostMode = null;
                    profile.CpuBoost = null;
                }
            });
            if (WindowsSchedule() is { } defaults)
            {
                int resetBoost = Math.Clamp(defaults.Ac.BoostMode, 0, 6);
                CustomEcoCpuBoost = CustomQuietCpuBoost = CustomBalancedCpuBoost = CustomPerfCpuBoost = CustomTurboCpuBoost = resetBoost;
                SetCpuBoostModeThreadSafe(resetBoost);
            }
            return result;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"[CpuSchedule] reset failed: {ex.Message}");
            return (false, "Could not reset the CPU schedules.");
        }
        finally { ExitModeSwitchGate(); }
    }
}
