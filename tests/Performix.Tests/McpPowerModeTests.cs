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

    private static MainViewModel CreatePlanTest(ModeHardware hardware)
    {
        var vm = Create(hardware, PowerSourceKind.Ac);
        // Keep scenario state in memory. No session saves, fan profile loads or live plans.
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        typeof(MainViewModel).GetField("_isRestoringSession", flags)!.SetValue(vm, true);
        typeof(MainViewModel).GetField("_fanStopping", flags)!.SetValue(vm, true);
        vm.PowerPlanTestExecutor = _ => (true, string.Empty);
        return vm;
    }

    [TestMethod]
    public void EnergySaver_PinsTheTargetSchemeAndStopsIfTheUserSwitchesPlans()
    {
        var target = Guid.NewGuid();
        var other = Guid.NewGuid();
        Guid active = other;
        var commands = new List<string>();
        bool Run(string command) { commands.Add(command); return true; }

        Assert.IsFalse(PowerLimitController.TrySetEnergySaver(target, true, () => active, Run));
        Assert.AreEqual(0, commands.Count);
        active = target;
        Assert.IsFalse(PowerLimitController.TrySetEnergySaver(target, true, () => active,
            command => { active = other; return Run(command); }));
        CollectionAssert.AreEqual(new[] { $"-setdcvalueindex {target:D} sub_energysaver esbattthreshold 100" }, commands);

        commands.Clear();
        active = target;
        Assert.IsTrue(PowerLimitController.TrySetEnergySaver(target, false, () => active, Run));
        CollectionAssert.AreEqual(new[] { $"-setdcvalueindex {target:D} sub_energysaver esbattthreshold 0",
            $"-setactive {target:D}" }, commands);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SameModeSelection_RepairsOnlyAnExternalPlanChange(bool viaMcp)
    {
        int writes = 0, toasts = 0;
        var vm = CreatePlanTest(new ModeHardware { BeforeWrite = _ => writes++ });
        var plans = new List<byte>();
        bool matches = true;
        vm.ModeToastPresenter = (_, _) => toasts++;
        vm.PowerPlanMatchesTestExecutor = _ => matches;
        vm.PowerPlanTestExecutor = mode =>
        {
            plans.Add(mode);
            matches = true;
            return (true, string.Empty);
        };
        async Task SelectCurrent()
        {
            if (viaMcp) Assert.IsTrue((await vm.ApplyExplicitModeSwitchAsync(1)).Applied);
            else await vm.SetModeAsync(1);
        }

        await SelectCurrent();
        Assert.IsEmpty(plans);
        Assert.AreEqual(0, toasts);
        matches = false;
        await SelectCurrent();
        await SelectCurrent();
        CollectionAssert.AreEqual(new byte[] { 1 }, plans);
        Assert.AreEqual(1, toasts);
        Assert.AreEqual(0, writes);
        Assert.IsNull(vm.PendingPowerMode);
        Assert.IsFalse(vm.IsModeSelectionPending());
    }

    [TestMethod]
    public async Task SameModeSourceEvent_RechecksPlanButDoesNotSwitchTheEc()
    {
        int writes = 0;
        var hardware = new ModeHardware { BeforeWrite = _ => writes++ };
        hardware.SetPowerMode(4);
        var vm = CreatePlanTest(hardware);
        vm.ActivePowerMode = 4;
        var plans = new List<byte>();
        vm.PowerPlanMatchesTestExecutor = _ => plans.Count != 0;
        vm.PowerPlanTestExecutor = mode => { plans.Add(mode); return (true, string.Empty); };
        var gate = (SemaphoreSlim)typeof(MainViewModel)
            .GetField("_modeSwitchGate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
        for (int i = 0; i < 2; i++)
        {
            vm.ApplyPowerProfileForSource(PowerSourceKind.Ac);
            Assert.IsTrue(await gate.WaitAsync(TimeSpan.FromSeconds(5)));
            gate.Release();
        }
        CollectionAssert.AreEqual(new byte[] { 4 }, plans);
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task SupersededSameModeProbe_CannotReapplyTheOldPlan()
    {
        var writes = new List<byte>();
        var plans = new List<byte>();
        var vm = CreatePlanTest(new ModeHardware { BeforeWrite = writes.Add });
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        vm.PowerPlanMatchesTestExecutor = _ =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return false;
        };
        vm.PowerPlanTestExecutor = mode => { plans.Add(mode); return (true, string.Empty); };
        var old = vm.SetModeAsync(1);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var latest = vm.ApplyExplicitModeSwitchAsync(4);
        release.Set();
        await old;
        Assert.IsTrue((await latest).Applied);
        CollectionAssert.AreEqual(new byte[] { 4 }, writes);
        CollectionAssert.AreEqual(writes, plans);
    }

    [TestMethod]
    public async Task SameModePlanRepair_RequiresFreshMatchingFirmwareReadback()
    {
        int writes = 0, planWrites = 0;
        var hardware = new ModeHardware { BeforeWrite = _ => writes++ };
        hardware.SetPowerMode(6);
        var vm = CreatePlanTest(hardware);
        vm.PowerPlanMatchesTestExecutor = _ => false;
        vm.PowerPlanTestExecutor = _ => { planWrites++; return (true, string.Empty); };
        await vm.SetModeAsync(1);
        Assert.AreEqual(0, writes);
        Assert.AreEqual(0, planWrites);
        Assert.AreEqual((byte)6, hardware.CurrentPowerMode);
    }

    [TestMethod]
    public async Task PlanFailure_ReportsActualModeAndAllowsSameTileRetryWithoutAnotherEcWrite()
    {
        var events = new List<string>();
        var hardware = new ModeHardware { BeforeWrite = mode => events.Add($"ec-{mode}") };
        var vm = CreatePlanTest(hardware);
        int calls = 0, confirmations = 0;
        vm.PowerPlanTestExecutor = mode =>
        {
            events.Add($"plan-{mode}");
            return ++calls == 1 ? (false, "plan missing") : (true, string.Empty);
        };
        vm.ModeToastPresenter = (_, _) => confirmations++;
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.ActivePowerMode)) events.Add($"ui-{vm.ActivePowerMode}");
        };
        try
        {
            var failed = await vm.ApplyExplicitModeSwitchAsync(0);
            Assert.IsFalse(failed.Applied);
            Assert.AreEqual((byte)0, failed.ActiveMode);
            Assert.Contains("plan missing", failed.Status);
            Assert.AreEqual(0, confirmations);
            Assert.AreEqual(ProfileManager.SourceProfileIndex(4), vm.AcPowerModeIndex);
            CollectionAssert.AreEqual(new[] { "ec-0", "plan-0", "ui-0" }, events);

            await vm.SetModeAsync(0);
            Assert.AreEqual(1, confirmations);
            Assert.AreEqual(ProfileManager.SourceProfileIndex(0), vm.AcPowerModeIndex);
            CollectionAssert.AreEqual(new[] { "ec-0", "plan-0", "ui-0", "plan-0", "ui-0" }, events);
        }
        finally { CancelCooldown(vm); }
    }

    [TestMethod]
    public async Task CancelledExplicitRequestWaitingForGate_DoesNotTouchFirmwareOrWindows()
    {
        int hardwareWrites = 0, planWrites = 0;
        var vm = CreatePlanTest(new ModeHardware { BeforeWrite = _ => hardwareWrites++ });
        vm.PowerPlanTestExecutor = _ => { planWrites++; return (true, string.Empty); };
        var gate = (SemaphoreSlim)typeof(MainViewModel)
            .GetField("_modeSwitchGate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
        using var cancel = new CancellationTokenSource();
        await gate.WaitAsync();
        try
        {
            var queued = vm.ApplyExplicitModeSwitchAsync(5, cancel.Token);
            cancel.Cancel();
            var result = await queued.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(result.Applied);
            Assert.AreEqual((byte)1, result.ActiveMode);
            Assert.AreEqual(0, hardwareWrites);
            Assert.AreEqual(0, planWrites);
        }
        finally { gate.Release(); }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Restore_UsesPlanOnlyAfterConfirmedFirmwareAndSurfacesWindowsFailure(bool rejectHardware)
    {
        var calls = new List<byte>();
        var vm = CreatePlanTest(new ModeHardware { RejectWrite = rejectHardware });
        vm.PowerPlanTestExecutor = mode => { calls.Add(mode); return (false, "plan unavailable"); };
        var apply = typeof(MainViewModel).GetMethod("ApplyPersistedHardwareSettings",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        var result = ((byte Mode, string Warning))apply.Invoke(vm, new object[] { (byte)5 })!;
        Assert.AreEqual(rejectHardware ? (byte)1 : (byte)5, result.Mode);
        CollectionAssert.AreEqual(rejectHardware ? Array.Empty<byte>() : new byte[] { 5 }, calls);
        if (!rejectHardware) Assert.Contains("plan unavailable", result.Warning);
    }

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
        var plans = new List<byte>();
        vm.PowerPlanTestExecutor = mode => { plans.Add(mode); return (true, string.Empty); };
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
            CollectionAssert.AreEqual(writes, plans);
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
        var plans = new List<byte>();
        vm.PowerPlanTestExecutor = mode => { plans.Add(mode); return (true, string.Empty); };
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
            CollectionAssert.AreEqual(writes, plans);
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
