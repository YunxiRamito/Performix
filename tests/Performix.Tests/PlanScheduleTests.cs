using System.Text.Json;
using PreySense.Core.Configuration;
using PreySense.Frontend.ViewModels;
using PreySense.Mode;
using static PreySense.Mode.CpuScheduling;

namespace PreySense.Tests;

[TestClass]
public sealed class PlanScheduleTests
{
    // The fake rejects any attempt to switch plans while resetting CPU overrides.
    private sealed class FakePlans(Guid active) : IPowerScheme
    {
        public Guid? Active() => active;
        public Guid? Unreadable { get; init; }
        public Guid? DenyDc { get; init; }
        public bool DenyActivation { get; init; }
        public uint MinimumAc { get; init; }
        public bool AcceptPowerCfg { get; init; }
        public List<string[]> Commands { get; } = [];
        public List<Guid> Activations { get; } = [];
        public List<Guid> Writes { get; } = [];
        private readonly Dictionary<(Guid Plan, bool Ac, Guid Setting), uint> _state = [];

        public uint Read(Guid scheme, bool ac, CpuPowerSetting setting, out uint value)
        {
            value = _state.GetValueOrDefault((scheme, ac, setting.Guid), setting == MaxProcessorState ? 100u : 0u);
            if (ac && setting == MinProcessorState) value = MinimumAc;
            return scheme == Unreadable ? 5u : 0u;
        }

        public uint Preference(Guid plan, bool ac)
        {
            Read(plan, ac, Epp, out uint value);
            return value;
        }

        public bool Write(Guid scheme, bool ac, CpuPowerSetting setting, uint value)
        {
            if (!ac && scheme == DenyDc) return false;
            Writes.Add(scheme);
            _state[(scheme, ac, setting.Guid)] = value;
            return true;
        }

        public bool Activate(Guid scheme)
        {
            Activations.Add(scheme);
            return !DenyActivation && scheme == active;
        }

        public bool Run(string[] arguments, out string error)
        {
            Commands.Add(arguments);
            error = "access denied";
            return AcceptPowerCfg && arguments.SequenceEqual(new[] { "/setactive", active.ToString() });
        }
    }

    private static CpuScheduleConfig Values(int ac, int dc) => new()
    {
        Ac = new(100, 0, ac, 0, 0),
        Dc = new(100, 0, dc, 0, 0)
    };

    [TestMethod]
    public void PlanChangeBeforeCpuEditCannotWriteTheOtherPlan()
    {
        var plans = new FakePlans(Guid.NewGuid());
        Assert.IsFalse(TryApply(Values(30, 44), plans, out _, expectedScheme: Guid.NewGuid()));
        Assert.IsEmpty(plans.Writes);
        Assert.IsEmpty(plans.Activations);
    }

    [TestMethod]
    public void ResetRestoresEachAcAndDcPairWithoutActivatingInactivePlans()
    {
        Guid active = Guid.NewGuid(), inactive = Guid.NewGuid();
        var plans = new FakePlans(active);
        var baselines = new Dictionary<Guid, CpuScheduleConfig>
        {
            [inactive] = Values(35, 75), [active] = Values(8, 40)
        };
        Assert.IsTrue(TryRestoreSchemes(baselines, plans, out var reason), reason);
        Assert.AreEqual(35u, plans.Preference(inactive, true));
        Assert.AreEqual(75u, plans.Preference(inactive, false));
        Assert.AreEqual(8u, plans.Preference(active, true));
        Assert.AreEqual(40u, plans.Preference(active, false));
        CollectionAssert.AreEqual(new[] { active }, plans.Activations);
    }

    [TestMethod]
    public void NoPlanIsTouchedWhenOneSnapshotCannotBeRestored()
    {
        Guid active = Guid.NewGuid(), missing = Guid.NewGuid();
        var plans = new FakePlans(active) { Unreadable = missing };
        var baselines = new Dictionary<Guid, CpuScheduleConfig>
        {
            [active] = Values(8, 40), [missing] = Values(35, 75)
        };
        Assert.IsFalse(TryRestoreSchemes(baselines, plans, out _));
        Assert.IsEmpty(plans.Writes);
        Assert.IsEmpty(plans.Activations);
    }

    [TestMethod]
    public void ResetAndRollbackCanRefreshOnlyTheSameActivePlanViaPowerCfg()
    {
        Guid active = Guid.NewGuid(), inactive = Guid.NewGuid();
        var plans = new FakePlans(active) { DenyActivation = true, AcceptPowerCfg = true, DenyDc = inactive };
        var baselines = new Dictionary<Guid, CpuScheduleConfig>
        {
            [active] = Values(11, 36), [inactive] = Values(35, 75)
        };
        Assert.IsFalse(TryRestoreSchemes(baselines, plans, out _));
        Assert.AreEqual(0u, plans.Preference(active, true));
        var activations = plans.Commands.Where(c => c[0] == "/setactive").ToArray();
        Assert.HasCount(2, activations);
        Assert.IsTrue(activations.All(c => c[1] == active.ToString()));
        baselines.Remove(inactive);
        Assert.IsTrue(TryRestoreSchemes(baselines, plans, out var status), status);
        Assert.AreEqual(11u, plans.Preference(active, true));
    }

    [TestMethod]
    public void NeverWritesAnAcMaximumBelowTheSelectedPlanMinimum()
    {
        var id = Guid.NewGuid();
        var plans = new FakePlans(id) { MinimumAc = 77 };
        var config = Values(5, 10);
        config.Ac = config.Ac with { MaxProcessorState = 76 };
        Assert.IsFalse(TryApply(config, plans, out var reason));
        StringAssert.Contains(reason, "minimum");
        Assert.IsFalse(TryRestoreSchemes(new Dictionary<Guid, CpuScheduleConfig> { [id] = config }, plans, out _));
        Assert.IsEmpty(plans.Writes);
        Assert.IsTrue(TryApply(config, plans, out _, applyAc: false, applyDc: true));
        Assert.AreEqual(10u, plans.Preference(id, false));
    }

    [TestMethod]
    public void ResetRollsBackBothPlansIfLaterDcWriteIsDenied()
    {
        Guid active = Guid.NewGuid(), inactive = Guid.NewGuid();
        var plans = new FakePlans(active) { DenyDc = inactive };
        var baselines = new Dictionary<Guid, CpuScheduleConfig>
        {
            [active] = Values(8, 40), [inactive] = Values(35, 75)
        };
        Assert.IsFalse(TryRestoreSchemes(baselines, plans, out _));
        Assert.AreEqual(0u, plans.Preference(inactive, true));
        Assert.AreEqual(0u, plans.Preference(active, true));
        Assert.AreEqual(0u, plans.Preference(active, false));
        Assert.IsTrue(plans.Activations.All(id => id == active));
    }

    [TestMethod]
    public void PerformanceAndBeastShareAnOriginalButKeepSeparateEdits()
    {
        Guid ultimate = Guid.NewGuid(), high = Guid.NewGuid();
        var tuning = new TuningConfig();
        tuning.CpuScheduleBaselines[ultimate] = Values(8, 40);
        tuning.CpuScheduleBaselines[high] = Values(35, 75);
        tuning.CpuSchedules["Performance"] = Values(10, 25);
        tuning = JsonSerializer.Deserialize<TuningConfig>(JsonSerializer.Serialize(tuning))!;
        Assert.AreEqual(10, MainViewModel.ScheduleForPlan(tuning, 4, ultimate)!.Ac.Epp);
        Assert.AreEqual(8, MainViewModel.ScheduleForPlan(tuning, 5, ultimate)!.Ac.Epp);
        Assert.AreEqual(40, MainViewModel.ScheduleForPlan(tuning, 5, ultimate)!.Dc.Epp);
        Assert.IsNull(MainViewModel.ScheduleForPlan(tuning, 1, high));
        Assert.IsNull(MainViewModel.ScheduleForPlan(tuning, 5, Guid.NewGuid()));
        tuning.CpuSchedules["Turbo"] = Values(0, 55);
        Assert.AreEqual(0, MainViewModel.ScheduleForPlan(tuning, 5, ultimate)!.Ac.Epp);
        Assert.AreEqual(10, MainViewModel.ScheduleForPlan(tuning, 4, ultimate)!.Ac.Epp);
    }

    [TestMethod]
    public void UntaggedBaselineCannotBeProjectedOnAnUnrelatedPlan()
    {
        var tuning = new TuningConfig { CpuScheduleBaselineAc = new() { ["PERFEPP"] = 33 } };
        tuning.CpuSchedules["Performance"] = Values(10, 25);
        Assert.IsFalse(MainViewModel.CanMigrateCpuBaseline(tuning, Values(10, 40)));
        Assert.IsTrue(MainViewModel.CanMigrateCpuBaseline(tuning, Values(10, 25)));
        tuning.CpuScheduleBaselines[Guid.NewGuid()] = Values(8, 40);
        Assert.IsFalse(MainViewModel.CanMigrateCpuBaseline(tuning, Values(10, 25)));
    }

    [TestMethod]
    public void LegacyBackupRequiresExactlyOneMatchingPlanAndACompleteScan()
    {
        Guid active = Guid.NewGuid(), copy = Guid.NewGuid();
        var current = Values(5, 33);
        Assert.IsFalse(ModePowerPlans.IsUniqueSchedule(active, current, [active, copy], _ => Values(5, 33)));
        Assert.IsFalse(ModePowerPlans.IsUniqueSchedule(active, current, [active, copy], id => id == copy ? null : current));
        Assert.IsFalse(ModePowerPlans.IsUniqueSchedule(active, current, [copy], _ => current));
        Assert.IsTrue(ModePowerPlans.IsUniqueSchedule(active, current, [active, copy], id => id == copy ? Values(5, 35) : current));
    }

    [TestMethod]
    public void OldFullSchedulesStillOwnBothSidesWhileSingleSourceEditsDoNot()
    {
        var old = JsonSerializer.Deserialize<CpuScheduleConfig>("{}")!;
        Assert.IsTrue(old.ApplyAc && old.ApplyDc);
        var tuning = new TuningConfig();
        var dcOnly = MainViewModel.MergeScheduleEdit(null, Values(90, 45), false, true);
        tuning.CpuSchedules["Balanced"] = dcOnly;
        tuning = JsonSerializer.Deserialize<TuningConfig>(JsonSerializer.Serialize(tuning))!;
        var live = Values(8, 76);
        var result = MainViewModel.ScheduleForPlan(tuning, 1, Guid.NewGuid(), live)!;
        Assert.IsFalse(result.ApplyAc);
        Assert.IsTrue(result.ApplyDc);
        Assert.AreEqual(8, result.Ac.Epp);
        Assert.AreEqual(45, result.Dc.Epp);
        var edit = MainViewModel.ResolveCpuSchedule(tuning, 1, 1, () => live)!;
        Assert.AreEqual(8, edit.Ac.Epp);
        Assert.AreEqual(45, edit.Dc.Epp);
        var merged = MainViewModel.MergeScheduleEdit(dcOnly, Values(15, 20), true, false);
        Assert.IsTrue(merged.ApplyAc && merged.ApplyDc);
        Assert.AreEqual(15, merged.Ac.Epp);
        Assert.AreEqual(45, merged.Dc.Epp);
    }

    [TestMethod]
    public void ASharedPlanRestoresOnlyTheSourceOwnedByTheOtherMode()
    {
        Guid id = Guid.NewGuid();
        var tuning = new TuningConfig();
        tuning.CpuScheduleBaselines[id] = Values(5, 50);
        tuning.CpuSchedules["Performance"] = MainViewModel.MergeScheduleEdit(null, Values(10, 99), true, false);
        var result = MainViewModel.ScheduleForPlan(tuning, 5, id, Values(10, 42))!;
        Assert.IsTrue(result.ApplyAc);
        Assert.IsFalse(result.ApplyDc);
        Assert.AreEqual(5, result.Ac.Epp);
        Assert.AreEqual(42, result.Dc.Epp);
    }

    [TestMethod]
    public void LegacyBoostCannotLeakBetweenPerformanceAndBeastOrOverrideAnExplicitSchedule()
    {
        Guid id = Guid.NewGuid();
        var tuning = new TuningConfig();
        var baseline = Values(5, 50);
        baseline.Ac = baseline.Ac with { BoostMode = 2 };
        baseline.Dc = baseline.Dc with { BoostMode = 1 };
        tuning.CpuScheduleBaselines[id] = baseline;
        tuning.Performance.CpuBoostMode = 0;
        var beast = MainViewModel.ScheduleForPlan(tuning, 5, id, Values(0, 0))!;
        Assert.AreEqual(2, beast.Ac.BoostMode);
        Assert.AreEqual(1, beast.Dc.BoostMode);
        tuning.CpuSchedules["Turbo"] = Values(1, 15);
        var perf = MainViewModel.ScheduleForPlan(tuning, 4, id, Values(1, 15))!;
        Assert.AreEqual(0, perf.Ac.BoostMode);
        Assert.AreEqual(0, perf.Dc.BoostMode);
        Assert.AreEqual(5, perf.Ac.Epp);
        Assert.AreEqual(50, perf.Dc.Epp);
        tuning.Turbo.CpuBoostMode = 3;
        Assert.AreEqual(0, MainViewModel.ScheduleForPlan(tuning, 5, id, baseline)!.Ac.BoostMode);
    }

    [TestMethod]
    public void InactiveModeCanBeSavedButCannotWriteTheActivePowerScheme()
    {
        var config = Values(8, 40);
        Assert.IsNull(MainViewModel.ValidateScheduleTarget(4, 1, false, true, config));
        Assert.IsNotNull(MainViewModel.ValidateScheduleTarget(4, 1, true, true, config));
        config.Ac = config.Ac with { MaxProcessorState = 90 };
        Assert.IsNotNull(MainViewModel.ValidateScheduleTarget(4, 4, true, true, config));
        Assert.IsNotNull(MainViewModel.ValidateScheduleTarget(5, 5, true, true, config));
        Assert.IsNull(MainViewModel.ValidateScheduleTarget(5, 5, true, false, config));
        Assert.IsNull(MainViewModel.ValidateScheduleTarget(1, 1, true, true, config));
    }
}
