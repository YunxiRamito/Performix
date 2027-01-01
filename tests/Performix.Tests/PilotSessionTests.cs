using System.Reflection;
using System.Runtime.CompilerServices;
using PreySense.Core.Configuration;
using PreySense.Core.Services;
using PreySense.Frontend.ViewModels;
using PreySense.Mode;

namespace PreySense.Tests;

[TestClass]
public sealed class PilotSessionTests
{
    private sealed class Probe : MockHardwareService, IHardwareService
    {
        public byte Mode { get; init; } = 4;
        public int Limit { get; init; }
        public bool Readable { get; init; } = true;
        public int Writes { get; private set; }

        PowerSourceKind IHardwareService.GetPowerSource() => PowerSourceKind.Battery;
        bool IHardwareService.TryGetPowerMode(out byte mode)
        {
            mode = Mode;
            return Readable;
        }
        int IHardwareService.GetBatteryChargeLimit() => Limit;
        bool IHardwareService.SetBatteryChargeLimit(int mode) { Writes++; return true; }
        bool IHardwareService.SetFanMode(byte mode) { Writes++; return true; }
        bool IHardwareService.SetPowerMode(byte mode) { Writes++; return true; }
    }

    // Exercise the merge without creating a window, hardware watchers, timers or a config store.
    private static MainViewModel Create()
    {
        var vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        Set(vm, "_pilot", true);
        Set(vm, "_acPowerModeIndex", ProfileManager.SourceProfileIndex(1));
        Set(vm, "_batteryPowerModeIndex", ProfileManager.SourceProfileIndex(6));
        vm.IsBatteryLimitEnabled = true;
        return vm;
    }

    private static void Set(MainViewModel vm, string field, object? value) =>
        typeof(MainViewModel).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(vm, value);

    private static (int, int, bool) Preferences(MainViewModel vm) =>
        (vm.AcPowerModeIndex, vm.BatteryPowerModeIndex, vm.IsBatteryLimitEnabled);

    [TestMethod]
    public void ResumeNotifiesTheTuningSessionEvenWhenTheModeIsUnchanged()
    {
        var vm = Create();
        vm.ActivePowerMode = 4;
        int observed = 0;
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainViewModel.ActivePowerMode)) observed++;
        };
        var probe = new Probe();
        vm.MergePilotObservation(MainViewModel.ReadPilotState(probe), false, Preferences(vm));
        Assert.AreEqual(1, observed);
        Assert.AreEqual(0, probe.Writes);
    }

    [TestMethod]
    public void FirstReadUsesTheLiveModeAndSeedsOnlyTheObservedSource()
    {
        var hardware = new Probe();
        var vm = Create();
        var before = Preferences(vm);
        vm.MergePilotObservation(MainViewModel.ReadPilotState(hardware), true, before);

        Assert.AreEqual((byte)4, vm.ActivePowerMode);
        Assert.IsFalse(vm.IsAcConnected);
        Assert.AreEqual(before.Item1, vm.AcPowerModeIndex);
        Assert.AreEqual(ProfileManager.SourceProfileIndex(4), vm.BatteryPowerModeIndex);
        Assert.IsFalse(vm.IsBatteryLimitEnabled);
        Assert.AreEqual(100, vm.BatteryLimitPercent);
        Assert.AreEqual(0, hardware.Writes);
    }

    [TestMethod]
    public void LaterReadDisplaysLiveValuesWithoutMarkingSavedFieldsDirty()
    {
        var vm = Create();
        var saved = new PreySenseConfig();
        saved.Session.ActivePowerMode = 1;
        saved.Session.AcPowerMode = 1;
        saved.Session.BatteryPowerMode = 6;
        saved.Battery.ChargeLimitEnabled = true;
        saved.Display.AutoRefreshRate = vm.IsAutoRefreshRateEnabled;
        saved.Battery.BatteryEnergySaver = vm.IsBatteryEnergySaverEnabled;
        var before = Preferences(vm);
        vm.MergePilotObservation(new(PowerSourceKind.Ac, 5, false), false, before);

        Assert.AreEqual((byte)5, vm.ActivePowerMode);
        Assert.IsFalse(vm.IsBatteryLimitEnabled);
        Assert.AreEqual(before.Item1, vm.AcPowerModeIndex);
        Assert.AreEqual(before.Item2, vm.BatteryPowerModeIndex);
        Assert.IsFalse(vm.SessionSettingsDiffer(saved));

        vm.ActivePowerMode = 4;
        Assert.IsTrue(vm.SessionSettingsDiffer(saved), "A later manual choice must still persist.");
        saved.Session.ActivePowerMode = 4;
        vm.IsBatteryLimitEnabled = true;
        vm.IsBatteryLimitEnabled = false;
        Assert.IsTrue(vm.SessionSettingsDiffer(saved), "A later battery edit must still persist.");
    }

    [TestMethod]
    public void UnsupportedOrUnreadableValuesNeverSeedAFallback()
    {
        foreach (var probe in new[] { new Probe { Mode = 2, Limit = -1 }, new Probe { Readable = false, Limit = 255 } })
        {
            var vm = Create();
            var before = Preferences(vm);
            var snapshot = MainViewModel.ReadPilotState(probe);
            Assert.IsNull(snapshot.ChargeLimit);
            Assert.AreEqual(byte.MaxValue, snapshot.Mode);
            vm.MergePilotObservation(snapshot, true, before);
            Assert.AreEqual(before, Preferences(vm));
            Assert.AreEqual(0, probe.Writes);
        }
    }

    [TestMethod]
    public void ANewSourceEventAndManualEditsWinOverTheEarlierRead()
    {
        var vm = Create();
        var before = Preferences(vm);
        Set(vm, "_sourceDuringRestore", PowerSourceKind.Battery);
        vm.IsBatteryLimitEnabled = false;
        vm.MergePilotObservation(new(PowerSourceKind.Ac, 4, true), true, before);
        Assert.IsFalse(vm.IsAcConnected);
        Assert.IsFalse(vm.IsBatteryLimitEnabled);
        Assert.AreEqual(before.Item1, vm.AcPowerModeIndex);
        Assert.AreEqual(before.Item2, vm.BatteryPowerModeIndex);
    }

    [TestMethod]
    public void OnlyARealTransitionInALaterPilotSessionMayApplyAPowerProfile()
    {
        var vm = Create();
        Assert.IsFalse(vm.ShouldApplySourceEvent(true), "The initial notification is not a transition.");
        Set(vm, "_lastAcState", true);
        Assert.IsFalse(vm.ShouldApplySourceEvent(true), "Ignore repeated AC notifications.");
        Assert.IsTrue(vm.ShouldApplySourceEvent(false));
        Set(vm, "_readingPilotState", true);
        Assert.IsFalse(vm.ShouldApplySourceEvent(false));
        Set(vm, "_readingPilotState", false);
        Set(vm, "_firstPilotRun", true);
        Assert.IsFalse(vm.ShouldApplySourceEvent(false));
        Set(vm, "_pilot", false);
        Assert.IsTrue(vm.ShouldApplySourceEvent(true), "An unmarked build keeps the original event handling.");
    }
}
