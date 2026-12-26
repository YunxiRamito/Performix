using System.Reflection;
using System.Runtime.CompilerServices;
using PreySense.Core.Configuration;
using PreySense.Core.Services;
using PreySense.Frontend.ViewModels;
using PreySense.Mode;

namespace PreySense.Tests;

[TestClass]
[DoNotParallelize]
public sealed class McpPowerModeTests
{
    private sealed class ModeHardware : MockHardwareService, IHardwareService
    {
        public bool RejectWrite { get; set; }
        public Action<byte>? BeforeWrite { get; set; }

        bool IHardwareService.SetPowerMode(byte mode)
        {
            BeforeWrite?.Invoke(mode);
            return !RejectWrite && base.SetPowerMode(mode);
        }
    }

    // Avoid starting the shell, hardware watchers or live power plan changes.
    private static MainViewModel Create(ModeHardware hardware, PowerSourceKind source)
    {
        var vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        void Set(string name, object value) => typeof(MainViewModel)
            .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(vm, value);
        Set("_hw", hardware);
        Set("_dispatcher", System.Windows.Threading.Dispatcher.CurrentDispatcher);
        Set("_modeSwitchLock", new object());
        Set("_modeSwitchGate", new SemaphoreSlim(1, 1));
        Set("_fanControlGate", new object());
        Set("_fanFollower", new FanCurveFollower());
        Set("_fanScheduler", new FanScheduler());
        Set("_currentPowerSource", source);
        Set("_activePowerMode", (byte)1);
        Set("_lastAppliedHardwareMode", (byte)0xFF);
        Set("_acPowerModeIndex", ProfileManager.SourceProfileIndex(4));
        Set("_batteryPowerModeIndex", ProfileManager.SourceProfileIndex(6));
        vm.ModeToastPresenter = (_, _) => { };
        vm.TuningConfigurationReader = () => new PreySenseConfig();
        vm.CpuBoostExecutor = _ => true;
        return vm;
    }

    private static void CancelCooldown(MainViewModel vm) =>
        typeof(MainViewModel).GetMethod("CancelPendingModeSwitch", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(vm, null);

    [TestMethod]
    public void UnknownMode_DoesNotPreventSavingOtherSessionPreferences()
    {
        var store = ConfigurationService.Instance;
        var original = store.GetSnapshot();
        var vm = Create(new ModeHardware(), PowerSourceKind.Ac);
        try
        {
            var saved = new PreySenseConfig();
            saved.Session.ActivePowerMode = 5;
            saved.Session.AcPowerMode = 1;
            store.Save(saved);
            vm.ActivePowerMode = byte.MaxValue;
            vm.PersistSessionSettings(includeLighting: false);
            var session = new ConfigurationService(store.ConfigPath).GetSnapshot().Session;
            Assert.AreEqual((byte)5, session.ActivePowerMode);
            Assert.AreEqual((byte)4, session.AcPowerMode);
        }
        finally { store.Save(original); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PowerEventsBehindGate_OnlyApplyLatestSource(bool duringRestore)
    {
        var store = ConfigurationService.Instance;
        var original = store.GetSnapshot();
        var writes = new List<byte>();
        var hardware = new ModeHardware { BeforeWrite = writes.Add };
        var vm = Create(hardware, PowerSourceKind.Ac);
        var gate = (SemaphoreSlim)typeof(MainViewModel)
            .GetField("_modeSwitchGate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
        var restoring = typeof(MainViewModel).GetField("_isRestoringSession", BindingFlags.Instance | BindingFlags.NonPublic)!;
        try
        {
            store.Save(new PreySenseConfig());
            vm.ActivePowerMode = 4;
            hardware.SetPowerMode(4);
            await gate.WaitAsync();
            try
            {
                restoring.SetValue(vm, duringRestore);
                vm.ApplyPowerProfileForSource(PowerSourceKind.Battery);
                if (!duringRestore)
                    vm.ApplyPowerProfileForSource(PowerSourceKind.Ac);
                else
                    Assert.AreEqual(PowerSourceKind.Battery, (PowerSourceKind?)typeof(MainViewModel)
                        .GetField("_sourceDuringRestore", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm));
            }
            finally
            {
                restoring.SetValue(vm, false);
                gate.Release();
            }
            // Wait behind the pending requests rather than relying on elapsed time.
            Assert.IsTrue(await gate.WaitAsync(TimeSpan.FromSeconds(15)));
            gate.Release();
            CollectionAssert.AreEqual(duringRestore ? new byte[] { 6 } : Array.Empty<byte>(), writes);
            Assert.AreEqual((byte)(duringRestore ? 6 : 4), vm.ActivePowerMode);
        }
        finally { store.Save(original); }
    }

    [TestMethod]
    [DataRow(PowerSourceKind.Ac)]
    [DataRow(PowerSourceKind.Battery)]
    public async Task RejectedManualSwitch_RestoresSelectionAndKeepsBothPreferences(PowerSourceKind source)
    {
        var store = ConfigurationService.Instance;
        var original = store.GetSnapshot();
        var hardware = new ModeHardware { RejectWrite = true };
        hardware.SetPowerMode(1);
        var vm = Create(hardware, source);
        try
        {
            store.Save(new PreySenseConfig());
            await vm.SetModeAsync(5);
            Assert.AreEqual((byte)1, vm.ActivePowerMode);
            Assert.IsTrue(vm.IsBalancedActive);
            Assert.IsFalse(vm.IsTurboActive);
            Assert.IsNull(vm.PendingPowerMode, "A cooldown is not a hardware operation.");
            vm.PersistSessionSettings(includeLighting: false);
            var restored = new ConfigurationService(store.ConfigPath).GetSnapshot().Session;
            Assert.AreEqual((byte)4, restored.AcPowerMode);
            Assert.AreEqual((byte)6, restored.BatteryPowerMode);
            Assert.AreEqual((byte)1, restored.ActivePowerMode);
        }
        finally
        {
            CancelCooldown(vm);
            store.Save(original);
        }
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(5)]
    public async Task ClickDuringExplicitSwitch_PreservesLatestRequestAndItsOriginalSource(int finalMode)
    {
        var store = ConfigurationService.Instance;
        var original = store.GetSnapshot();
        var hardware = new ModeHardware();
        hardware.SetPowerMode(1);
        var vm = Create(hardware, PowerSourceKind.Ac);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var writes = new List<byte>();
        hardware.BeforeWrite = mode =>
        {
            writes.Add(mode);
            if (mode != 0) return;
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException();
        };
        try
        {
            store.Save(new PreySenseConfig());
            var first = vm.ApplyExplicitModeSwitchAsync(0);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Task click;
            try
            {
                click = vm.SetModeAsync(finalMode);
                await vm.SetModeAsync(4);
                await vm.SetModeAsync(finalMode);
                Assert.AreEqual((byte)finalMode, vm.PeekPendingOrActiveMode());
                Assert.AreEqual((byte)1, vm.ActivePowerMode, "Only the highlight may be ahead of hardware.");
                Assert.AreEqual(ProfileManager.SourceProfileIndex(4), vm.AcPowerModeIndex);
                // Change the reported source without issuing an automatic profile switch.
                typeof(MainViewModel).GetField("_currentPowerSource", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(vm, PowerSourceKind.Battery);
            }
            finally { release.Set(); }

            var response = await first;
            await click;
            Assert.IsTrue(response.Applied);
            Assert.AreEqual((byte)0, response.ActiveMode);
            CollectionAssert.AreEqual(new byte[] { 0, (byte)finalMode }, writes);
            Assert.IsNull(vm.PendingPowerMode);
            Assert.AreEqual((byte)finalMode, vm.ActivePowerMode);
            Assert.IsTrue(vm.TryGetPowerMode(out byte actual));
            Assert.AreEqual((byte)finalMode, actual);
            var saved = new ConfigurationService(store.ConfigPath).GetSnapshot().Session;
            Assert.AreEqual((byte)finalMode, saved.AcPowerMode);
            Assert.AreEqual((byte)6, saved.BatteryPowerMode);
            Assert.AreEqual((byte)finalMode, saved.ActivePowerMode);
        }
        finally
        {
            release.Set();
            CancelCooldown(vm);
            store.Save(original);
        }
    }

    [TestMethod]
    public async Task CancelledClickWaitingForGate_CannotConsumeTheNextBurst()
    {
        var store = ConfigurationService.Instance;
        var original = store.GetSnapshot();
        var writes = new List<byte>();
        var hardware = new ModeHardware { BeforeWrite = writes.Add };
        var vm = Create(hardware, PowerSourceKind.Ac);
        var gate = (SemaphoreSlim)typeof(MainViewModel)
            .GetField("_modeSwitchGate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
        try
        {
            store.Save(new PreySenseConfig());
            // Hold the hardware gate until all three requests are queued. The first
            // click's old waiter must not consume the last click before the MCP write.
            await gate.WaitAsync();
            Task cancelled = vm.SetModeAsync(5);
            var immediate = vm.ApplyExplicitModeSwitchAsync(0);
            Task latest = vm.SetModeAsync(4);
            gate.Release();
            await Task.WhenAll(cancelled, immediate, latest).WaitAsync(TimeSpan.FromSeconds(15));

            CollectionAssert.AreEqual(new byte[] { 0, 4 }, writes);
            Assert.AreEqual((byte)4, vm.ActivePowerMode);
            Assert.AreEqual((byte)4, store.GetSnapshot().Session.AcPowerMode);
            Assert.IsNull(vm.PendingPowerMode);
        }
        finally
        {
            CancelCooldown(vm);
            store.Save(original);
        }
    }

    [TestMethod]
    [DataRow(PowerSourceKind.Ac, 0, 6)]
    [DataRow(PowerSourceKind.Battery, 4, 0)]
    [DataRow(PowerSourceKind.Unknown, 4, 6)]
    public async Task ExplicitSwitch_OnlyRemembersSuccessfulWriteForItsSource(
        PowerSourceKind source, int expectedAc, int expectedBattery)
    {
        var store = ConfigurationService.Instance;
        var original = store.GetSnapshot();
        try
        {
            var config = new PreySenseConfig();
            config.Session.AcPowerMode = 4;
            config.Session.BatteryPowerMode = 6;
            store.Save(config);
            var hardware = new ModeHardware { RejectWrite = true };
            var vm = Create(hardware, source);

            // The firmware was already in Quiet when the write failed.
            hardware.SetPowerMode(0);
            var failed = await vm.ApplyExplicitModeSwitchAsync(0);
            Assert.AreEqual((byte)0, failed.ActiveMode);
            Assert.IsFalse(failed.Applied);
            Assert.AreEqual(ProfileManager.SourceProfileIndex(4), vm.AcPowerModeIndex);
            Assert.AreEqual(ProfileManager.SourceProfileIndex(6), vm.BatteryPowerModeIndex);
            Assert.AreEqual((byte)4, store.GetSnapshot().Session.AcPowerMode);
            Assert.AreEqual((byte)6, store.GetSnapshot().Session.BatteryPowerMode);

            hardware.RejectWrite = false;
            var succeeded = await vm.ApplyExplicitModeSwitchAsync(0);
            Assert.IsTrue(succeeded.Applied);
            Assert.AreEqual((byte)0, succeeded.ActiveMode);
            Assert.AreNotEqual(failed.Status, succeeded.Status);
            var saved = store.GetSnapshot().Session;
            Assert.AreEqual((byte)expectedAc, saved.AcPowerMode);
            Assert.AreEqual((byte)expectedBattery, saved.BatteryPowerMode);
        }
        finally { store.Save(original); }
    }
}
