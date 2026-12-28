using PreySense.Core.Configuration;
using PreySense.Frontend.ViewModels;
using PreySense.Mode;

namespace PreySense.Tests;

/// <summary>Pure-logic tests for the powercfg SUB_PROCESSOR mapping (no powercfg is executed).</summary>
[TestClass]
public sealed class CpuSchedulingTests
{
    [TestMethod]
    public void ApplyArgumentsUseTheProbedGuidsAndSetactive()
    {
        var values = CpuScheduling.CpuScheduleValues.Default(95, 2, 30, 100, 100, 4400);
        var ac = CpuScheduling.BuildApplyArguments(values, ac: true).ToArray();

        Assert.HasCount(7, ac);
        CollectionAssert.AreEqual(
            new[] { "/setacvalueindex", "SCHEME_CURRENT", "SUB_PROCESSOR", "bc5038f7-23e0-4960-96da-33abaf5935ec", "95" },
            ac[0]);
        Assert.AreEqual("be337238-0d82-4146-a960-4f3749d470c7", ac[1][3]);
        Assert.AreEqual("2", ac[1][4]);
        Assert.AreEqual("36687f9e-e3a5-4dbf-b1dc-15eb381c6863", ac[2][3]);
        Assert.AreEqual("0cc5b647-c1df-4637-891a-dec35c318583", ac[3][3]);
        Assert.AreEqual("ea062031-0e34-4ff1-9b6d-eb1059334028", ac[4][3]);
        Assert.AreEqual("75b0ae3f-bce9-45a7-8c89-c9611c25e100", ac[5][3]);
        Assert.AreEqual("4400", ac[5][4]);
        CollectionAssert.AreEqual(new[] { "/setactive", "SCHEME_CURRENT" }, ac[6]);
    }

    [TestMethod]
    public void DcArgumentsUseSetdcvalueindex()
    {
        var values = CpuScheduling.CpuScheduleValues.Default(50, 0, 80);
        var dc = CpuScheduling.BuildApplyArguments(values, ac: false).ToArray();
        Assert.AreEqual("/setdcvalueindex", dc[0][0]);
        Assert.AreEqual("50", dc[0][4]);
        Assert.AreEqual(CpuScheduling.MaxProcessorFrequency.Guid.ToString(), dc[^2][3]);
        Assert.AreEqual("0", dc[^2][4]);
    }

    [TestMethod]
    public void UncappedScheduleClearsBothLimitsAndRetriesOnlyTheFailedIndex()
    {
        var power = new TestScheme { FailNativeDcLimit = true };
        Assert.IsTrue(CpuScheduling.TryApply(new(), power, out var message), message);
        Assert.AreEqual(0u, power.Index(true));
        Assert.AreEqual(0u, power.Index(false));
        Assert.HasCount(1, power.Commands);
        CollectionAssert.AreEqual(new[] { "/setdcvalueindex", power.Id.ToString(), "SUB_PROCESSOR",
            CpuScheduling.MaxProcessorFrequency.Guid.ToString(), "0" }, power.Commands[0]);
        Assert.AreEqual(1, power.Activations);
    }

    [TestMethod]
    public void UnsupportedLimitAcceptsOnlyAnUncappedRequestOnThatSide()
    {
        var power = new TestScheme { AcLimitReadError = 2 };
        var config = new CpuScheduling.CpuScheduleConfig
        {
            Dc = CpuScheduling.CpuScheduleValues.Default(80, 0, 50, maxFrequencyMhz: 2250)
        };
        Assert.IsTrue(CpuScheduling.TryApply(config, power, out _));
        Assert.AreEqual(0, power.AcLimitWrites);
        Assert.AreEqual(2250u, power.Index(false));

        config.Ac = config.Ac with { MaxFrequencyMhz = 3600 };
        int written = power.Writes;
        Assert.IsFalse(CpuScheduling.TryApply(config, power, out _));
        Assert.AreEqual(written, power.Writes);
    }

    [TestMethod]
    public void AccessDeniedReadingLimitDoesNotMeanUncapped()
    {
        var power = new TestScheme { AcLimitReadError = 5 };
        Assert.IsFalse(CpuScheduling.TryApply(new(), power, out _));
        Assert.AreEqual(0, power.Writes);
        Assert.IsEmpty(power.Commands);
    }

    [TestMethod]
    public void DeniedClearAndStaleReadbackBothFail()
    {
        var denied = new TestScheme { FailNativeDcLimit = true, DenyCommand = true };
        Assert.IsFalse(CpuScheduling.TryApply(new(), denied, out string message));
        StringAssert.Contains(message, "PROCFREQMAX");
        Assert.AreEqual(0, denied.Activations);
        Assert.AreEqual(3200u, denied.Index(true));
        Assert.AreEqual(3200u, denied.Index(false));

        var ignored = new TestScheme { IgnoreDcLimit = true };
        Assert.IsFalse(CpuScheduling.TryApply(new(), ignored, out _));
        Assert.AreEqual(3200u, ignored.Index(false));
        Assert.AreEqual(3200u, ignored.Index(true));
        Assert.AreEqual(2, ignored.Activations); // initial activation and rollback
    }

    [TestMethod]
    public void ChangingSchemeDoesNotReactivateThePreviousPlan()
    {
        var power = new TestScheme { ChangeSchemeAfterWrites = true };
        Assert.IsFalse(CpuScheduling.TryApply(new(), power, out _));
        Assert.AreEqual(0, power.Activations);
        Assert.IsEmpty(power.Commands);
    }

    [TestMethod]
    public void PreviouslyReadableLimitCannotBecomeUnknownDuringVerification()
    {
        var power = new TestScheme { LoseAcLimitOnActivation = true };
        Assert.IsFalse(CpuScheduling.TryApply(new(), power, out string message));
        StringAssert.Contains(message, "could not be restored");
        Assert.AreEqual(3200u, power.Index(false));
    }

    [TestMethod]
    public void RollbackPreservesInterveningChangesAndReportsPartialRestore()
    {
        var power = new TestScheme { FailNativeDcLimit = true, DenyCommand = true, ConcurrentAcEdit = true };
        Assert.IsFalse(CpuScheduling.TryApply(new(), power, out string message));
        Assert.AreEqual(2800u, power.Index(true));
        Assert.AreEqual(3200u, power.Index(false));
        StringAssert.Contains(message, "could not be restored");
    }

    [TestMethod]
    public void ManualSingleSideEditLeavesOtherSideUntouchedAndSkipsRedundantWrites()
    {
        foreach (bool ac in new[] { true, false })
        {
            var power = new TestScheme();
            var config = CpuScheduling.CpuScheduleConfig.DefaultForMode(4);
            Assert.IsTrue(CpuScheduling.TryApply(config, power, out _, applyAc: ac, applyDc: !ac));
            Assert.AreEqual(0u, power.Index(ac));
            Assert.AreEqual(3200u, power.Index(!ac));
            Assert.AreEqual(ac ? 0 : power.Writes, power.DcWrites);
            int count = power.Writes;
            Assert.IsTrue(CpuScheduling.TryApply(config, power, out _, applyAc: ac, applyDc: !ac));
            Assert.AreEqual(count, power.Writes);
            Assert.AreEqual(1, power.Activations);
        }
    }

    [TestMethod]
    public void ActiveUnsavedModeUsesTheRealSchemeAndSurfacesReadFailures()
    {
        var tuning = new TuningConfig();
        var live = new CpuScheduling.CpuScheduleConfig
        {
            Ac = CpuScheduling.CpuScheduleValues.Default(100, 2, 33),
            Dc = CpuScheduling.CpuScheduleValues.Default(83, 2, 50, 12, 100, 2200)
        };
        Assert.AreSame(live, MainViewModel.ResolveCpuSchedule(tuning, 4, 4, () => live));
        Assert.IsNull(MainViewModel.ResolveCpuSchedule(tuning, 4, 4, () => null));
        var other = MainViewModel.ResolveCpuSchedule(tuning, 1, 4, () => throw new InvalidOperationException());
        Assert.AreEqual(CpuScheduling.CpuScheduleConfig.DefaultForMode(1).Dc, other?.Dc);
        var applying = MainViewModel.ResolveCpuSchedule(tuning, 1, 4, () => live, applyNow: true);
        Assert.AreEqual(2200, applying?.Dc.MaxFrequencyMhz);
        Assert.AreEqual(live.Ac, applying?.Ac);
        Assert.IsNull(MainViewModel.ResolveCpuSchedule(tuning, 1, 4, () => null, applyNow: true));
        tuning.CpuSchedules["Performance"] = CpuScheduling.CpuScheduleConfig.DefaultForMode(4);
        var saved = MainViewModel.ResolveCpuSchedule(tuning, 4, 4, () => throw new InvalidOperationException());
        Assert.AreEqual(tuning.CpuSchedules["Performance"].Ac, saved?.Ac);
    }

    [TestMethod]
    public void MissingBaselineFieldsPreserveWindowsValuesIncludingBatteryLimit()
    {
        var current = new CpuScheduling.CpuScheduleConfig
        {
            Ac = CpuScheduling.CpuScheduleValues.Default(100, 4, 8, maxFrequencyMhz: 3625),
            Dc = CpuScheduling.CpuScheduleValues.Default(83, 2, 50, 12, 100, 2200)
        };
        var tuning = new TuningConfig { CpuScheduleBaselineAc = new() { ["PERFEPP"] = 33 } };
        var restored = MainViewModel.RestoreCpuSchedule(tuning, current);
        Assert.AreEqual(current.Ac with { Epp = 33 }, restored.Ac);
        Assert.AreEqual(current.Dc, restored.Dc);
        var editor = MainViewModel.ResolveCpuSchedule(tuning, 4, 4, () => restored);
        Assert.AreEqual(33, editor?.Ac.Epp);
        Assert.AreEqual(2200, editor?.Dc.MaxFrequencyMhz);
    }

    [TestMethod]
    public async Task ResetLeavesBoostUnmanagedAcrossModeSwitchAndSessionRestore()
    {
        var vm = (MainViewModel)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        var config = new PreySenseConfig();
        vm.TuningConfigurationReader = () => config;
        int writes = 0;
        vm.CpuBoostExecutor = _ => { writes++; return true; };
        Assert.IsTrue(vm.ApplyCpuSchedulingOrBoostForMode(4, out _));
        await vm.ApplyCpuSchedulingOrBoostForModeAsync(4);
        Assert.AreEqual(0, writes);
    }

    // Exercise both native and command paths without invoking powercfg or changing the host.
    private sealed class TestScheme : CpuScheduling.IPowerScheme
    {
        private readonly Dictionary<(bool, Guid), uint> _values = new();
        public Guid Id { get; } = Guid.NewGuid();
        public uint AcLimitReadError { get; init; }
        public bool FailNativeDcLimit { get; init; }
        public bool IgnoreDcLimit { get; init; }
        public bool DenyCommand { get; init; }
        public bool ChangeSchemeAfterWrites { get; init; }
        public bool LoseAcLimitOnActivation { get; init; }
        public bool ConcurrentAcEdit { get; init; }
        public int Activations { get; private set; }
        public int Writes { get; private set; }
        public int DcWrites { get; private set; }
        public int AcLimitWrites { get; private set; }
        public List<string[]> Commands { get; } = [];

        public Guid? Active() => ChangeSchemeAfterWrites && Writes > 0 ? Guid.Empty : Id;
        public uint Index(bool ac) =>
            _values.GetValueOrDefault((ac, CpuScheduling.MaxProcessorFrequency.Guid), 3200u);

        public uint Read(Guid scheme, bool ac, CpuPowerSetting setting, out uint value)
        {
            bool frequency = setting == CpuScheduling.MaxProcessorFrequency;
            value = frequency ? Index(ac) : _values.GetValueOrDefault((ac, setting.Guid));
            if (ac && frequency && LoseAcLimitOnActivation && Activations > 0) return 2;
            return ac && frequency ? AcLimitReadError : 0;
        }

        public bool Write(Guid scheme, bool ac, CpuPowerSetting setting, uint value)
        {
            Writes++;
            if (!ac) DcWrites++;
            if (setting == CpuScheduling.MaxProcessorFrequency)
            {
                if (ac) AcLimitWrites++;
                else if (FailNativeDcLimit)
                {
                    if (ConcurrentAcEdit) _values[(true, setting.Guid)] = 2800u;
                    return false;
                }
                else if (IgnoreDcLimit) return true;
            }
            _values[(ac, setting.Guid)] = value;
            return true;
        }

        public bool Activate(Guid scheme)
        {
            Activations++;
            return scheme == Id;
        }

        public bool Run(string[] arguments, out string error)
        {
            Commands.Add(arguments);
            error = DenyCommand ? "denied" : "";
            if (DenyCommand) return false;
            _values[(arguments[0] == "/setacvalueindex", Guid.Parse(arguments[3]))] =
                uint.Parse(arguments[4], System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }
    }

    [TestMethod]
    public void ValuesAreClampedToTheOemRanges()
    {
        var values = new CpuScheduling.CpuScheduleValues(150, 9, -5, 200, -10).Clamp();
        Assert.AreEqual(100, values.MaxProcessorState);
        Assert.AreEqual(6, values.BoostMode);
        Assert.AreEqual(0, values.Epp);
        Assert.AreEqual(100, values.CoreParkingMin);
        Assert.AreEqual(0, values.CoreParkingMax);
        Assert.AreEqual(0, values.MaxFrequencyMhz);

        var clampedHigh = new CpuScheduling.CpuScheduleValues(100, 2, 0, 100, 100, 9999).Clamp();
        Assert.AreEqual(8000, clampedHigh.MaxFrequencyMhz);
        var clampedLow = new CpuScheduling.CpuScheduleValues(100, 2, 0, 100, 100, -100).Clamp();
        Assert.AreEqual(0, clampedLow.MaxFrequencyMhz);
    }

    [TestMethod]
    public void ModeDefaultsAreConservativeForQuietAndOpenForTurbo()
    {
        var quiet = CpuScheduling.CpuScheduleConfig.DefaultForMode(0);
        var turbo = CpuScheduling.CpuScheduleConfig.DefaultForMode(5);
        Assert.IsLessThan(turbo.Ac.MaxProcessorState, quiet.Ac.MaxProcessorState);
        Assert.AreEqual(100, turbo.Ac.MaxProcessorState);
        Assert.AreEqual(0, quiet.Ac.BoostMode); // Quiet disables Turbo boost
        Assert.IsGreaterThanOrEqualTo(50, quiet.Ac.Epp);
        Assert.AreEqual(0, turbo.Ac.Epp);
    }

    [TestMethod]
    public void SettingGuidsMatchTheProbeDocument()
    {
        Assert.AreEqual("bc5038f7-23e0-4960-96da-33abaf5935ec", CpuScheduling.MaxProcessorState.Guid.ToString());
        Assert.AreEqual("be337238-0d82-4146-a960-4f3749d470c7", CpuScheduling.BoostMode.Guid.ToString());
        Assert.AreEqual("36687f9e-e3a5-4dbf-b1dc-15eb381c6863", CpuScheduling.Epp.Guid.ToString());
        Assert.AreEqual("75b0ae3f-bce9-45a7-8c89-c9611c25e100", CpuScheduling.MaxProcessorFrequency.Guid.ToString());
        Assert.AreEqual("893dee8e-2bef-41e0-89c6-b55d0929964c", CpuScheduling.MinProcessorState.Guid.ToString());
        Assert.AreEqual(Guid.Parse("54533251-82be-4824-96c1-47b60b740d00"), Guid.Parse(CpuScheduling.SubProcessorGuid));
    }
}
