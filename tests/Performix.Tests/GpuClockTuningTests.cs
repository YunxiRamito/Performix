using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using PreySense.Core.Configuration;
using PreySense.Core.Hardware;
using PreySense.Core.Services;
using PreySense.Frontend.ViewModels;
using PreySense.Gpu;

namespace PreySense.Tests;

[TestClass]
public class GpuClockTuningTests
{
    private sealed class Clocks : IGpuClockTuning
    {
        public int Reads, Writes;
        public bool Success = true;
        public GpuClockOffsets? Applied;
        public GpuClockOffsets? ObservedAfterRejection;
        public bool TryReadClockTuning(out GpuClockTuningState? state, out string status)
        {
            Reads++;
            if (!Success && Writes > 0 && ObservedAfterRejection is null)
            {
                state = null;
                status = "driver unavailable";
                return false;
            }
            var observed = Success ? Applied : ObservedAfterRejection;
            state = new(new(0, 500), new(0, 3200), Writes == 0 ? default : observed.GetValueOrDefault());
            status = "ready";
            return true;
        }
        public bool TryApplyClockOffsets(GpuClockOffsets offsets, out string status)
        {
            Writes++; Applied = offsets; status = Success ? "verified" : "readback mismatch";
            return Success;
        }
    }

    private static MainViewModel Create(ModeTuningConfig profile, Clocks clocks)
    {
        var vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        typeof(MainViewModel).GetField("_hw", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(vm, new MockHardwareService());
        vm.TuningConfigurationReader = () => new PreySenseConfig { Tuning = new() { Balanced = profile } };
        vm.GpuClockTuningController = clocks;
        return vm;
    }

    private static MainViewModel CreateResetVm(Clocks clocks, string path, SemaphoreSlim gate)
    {
        var vm = Create(new(), clocks);
        typeof(MainViewModel).GetField("_modeSwitchGate", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(vm, gate);
        typeof(MainViewModel).GetField("_modeSwitchLock", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(vm, new object());
        vm.ActivePowerMode = 1;
        vm.TuningConfigurationStore = new ConfigurationService(path);
        vm.TuningConfigurationStore.Update(cfg =>
        {
            int i = 0;
            foreach (var profile in Profiles(cfg.Tuning))
            {
                profile.ApplyGpuClockOffsets = true;
                profile.GpuCoreClockOffsetMhz = ++i * 5;
                profile.GpuMemoryClockOffsetMhz = i * 100;
            }
        });
        return vm;
    }

    private static ModeTuningConfig[] Profiles(TuningConfig config) =>
        [config.Eco, config.Quiet, config.Balanced, config.Performance, config.Turbo];

    [TestMethod]
    public async Task ClockOnlySave_DoesNotTurnOffCpuOrGpuPowerLimits()
    {
        string directory = Directory.CreateTempSubdirectory("PerformixClockSave-").FullName;
        using var gate = new SemaphoreSlim(1, 1);
        try
        {
            var clocks = new Clocks();
            string path = Path.Combine(directory, ConfigurationService.ConfigFileName);
            var vm = CreateResetVm(clocks, path, gate);
            vm.TuningConfigurationStore!.Update(cfg =>
            {
                cfg.Tuning.Balanced.ApplyCpuLimits = true;
                cfg.Tuning.Balanced.ApplyGpuLimits = true;
            });
            bool ok = await vm.ApplyTuningProfileAsync(1, 0, 0, 0, new(0, 0, 0), persist: true,
                applyCpuLimits: false, applyGpuLimits: false, clockOffsets: new GpuClockOffsets(25, 300),
                applyGpuClockOffsets: true);
            Assert.IsTrue(ok, vm.DiagnosticMessage);
            Assert.AreEqual(new GpuClockOffsets(25, 300), vm.GpuClockTuningState!.Current);
            var profile = new ConfigurationService(path).GetSnapshot().Tuning.Balanced;
            Assert.IsTrue(profile.ApplyCpuLimits);
            Assert.IsTrue(profile.ApplyGpuLimits);
            Assert.AreEqual(25, profile.GpuCoreClockOffsetMhz);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void SessionRestore_NeverReplaysClocksEvenWithDriverTuning(bool driverEnabled)
    {
        var clocks = new Clocks();
        var vm = Create(new()
        {
            ApplyGpuClockOffsets = true, GpuCoreClockOffsetMhz = 25, GpuMemoryClockOffsetMhz = 300,
            ApplyCpuLimits = true, CpuPl1Watts = 45, CpuPl2Watts = 80, TauSeconds = 56
        }, clocks);
        typeof(MainViewModel).GetField("_isHardwareTuningEnabled", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(vm, driverEnabled);
        int driverCalls = 0;
        vm.DriverTuningExecutor = _ => { driverCalls++; return new(true, "ok"); };
        var result = vm.RestoreSavedPowerMode(1, allowGpuClockReplay: false);
        Assert.IsTrue(result.Success, result.Status);
        Assert.AreEqual(driverEnabled ? 1 : 0, driverCalls);
        Assert.AreEqual(0, clocks.Reads);
        Assert.AreEqual(0, clocks.Writes);
    }

    [TestMethod]
    public void ModeSwitch_DriverDisabled_ReplaysOnlySavedClockOffsets()
    {
        var clocks = new Clocks();
        var vm = Create(new()
        {
            ApplyGpuClockOffsets = true, GpuCoreClockOffsetMhz = 25, GpuMemoryClockOffsetMhz = 300,
            ApplyCpuLimits = true, CpuPl1Watts = 45, CpuPl2Watts = 80, TauSeconds = 56
        }, clocks);
        vm.DriverTuningExecutor = _ => throw new AssertFailedException("Driver writes are disabled.");
        var result = vm.RestoreSavedPowerMode(1);
        Assert.IsTrue(result.Success, result.Status);
        Assert.AreEqual(new GpuClockOffsets(25, 300), clocks.Applied);
    }

    [TestMethod]
    [DataRow(false, true)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    [DataRow(true, false)]
    public async Task RejectedWrite_RefreshesLiveStateAndLeavesProfileIntact(bool reset, bool canRead)
    {
        string directory = Directory.CreateTempSubdirectory("PerformixClockReject-").FullName;
        using var gate = new SemaphoreSlim(1, 1);
        try
        {
            var clocks = new Clocks { Success = false, ObservedAfterRejection = canRead ? new GpuClockOffsets(10, 200) : null };
            string path = Path.Combine(directory, ConfigurationService.ConfigFileName);
            var vm = CreateResetVm(clocks, path, gate);
            await vm.RefreshGpuClockTuningAsync();
            Assert.IsNotNull(vm.GpuClockTuningState);
            if (reset)
            {
                var result = await vm.ResetGpuClockOffsetsAsync();
                Assert.IsFalse(result.Success);
                Assert.AreEqual("readback mismatch", result.Status);
            }
            else
            {
                Assert.IsFalse(await vm.ApplyTuningProfileAsync(1, 0, 0, 0, new(0, 0, 0), persist: true,
                    applyCpuLimits: false, applyGpuLimits: false, clockOffsets: new GpuClockOffsets(25, 300),
                    applyGpuClockOffsets: true));
                Assert.Contains("readback mismatch", vm.DiagnosticMessage);
            }
            Assert.AreEqual(1, clocks.Writes);
            Assert.AreEqual(1, gate.CurrentCount);
            Assert.AreEqual(clocks.ObservedAfterRejection, vm.GpuClockTuningState?.Current);
            Assert.AreEqual(canRead, vm.IsGpuClockTuningAvailable);
            var profile = new ConfigurationService(path).GetSnapshot().Tuning.Balanced;
            Assert.IsTrue(profile.ApplyGpuClockOffsets);
            Assert.AreEqual(15, profile.GpuCoreClockOffsetMhz);
            Assert.AreEqual(300, profile.GpuMemoryClockOffsetMhz);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public async Task PendingLiveApply_CannotFollowModeSwitchIntoAnotherProfile()
    {
        string directory = Directory.CreateTempSubdirectory("PerformixClockQueue-").FullName;
        using var gate = new SemaphoreSlim(0, 1);
        try
        {
            var clocks = new Clocks();
            string path = Path.Combine(directory, ConfigurationService.ConfigFileName);
            var vm = CreateResetVm(clocks, path, gate);
            var pending = vm.ApplyTuningProfileAsync(1, 0, 0, 0, new(0, 0, 0), persist: true,
                applyCpuLimits: false, applyGpuLimits: false, clockOffsets: new GpuClockOffsets(25, 300),
                applyGpuClockOffsets: true);
            Assert.IsFalse(pending.IsCompleted);
            vm.ActivePowerMode = 5;
            gate.Release();
            Assert.IsFalse(await pending);
            Assert.Contains("active power mode changed", vm.DiagnosticMessage);
            Assert.AreEqual(0, clocks.Reads);
            Assert.AreEqual(0, clocks.Writes);
            Assert.AreEqual(1, gate.CurrentCount);
            Assert.IsFalse(vm.IsBusy);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public void ResetPreview_ResolvesScopeAndRejectsAmbiguousOrUnknownTargets()
    {
        var inactive = new MainViewModel.GpuClockResetPlan(1, requestedMode: 0);
        CollectionAssert.AreEqual(new byte[] { 0 }, inactive.Modes.ToArray());
        Assert.IsFalse(inactive.ApplyNow);
        Assert.IsTrue(new MainViewModel.GpuClockResetPlan(1).ApplyNow);
        Assert.IsFalse(new MainViewModel.GpuClockResetPlan(1, applyNow: false).ApplyNow);
        Assert.IsTrue(new MainViewModel.GpuClockResetPlan(1, requestedMode: 0, applyNow: true).ApplyNow);
        Assert.ThrowsExactly<ArgumentException>(() => new MainViewModel.GpuClockResetPlan(1, 0, allModes: true));
        Assert.ThrowsExactly<ArgumentException>(() => new MainViewModel.GpuClockResetPlan(0xFF));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ResetSavedOnly_NoGpuAccessAndOtherModesSurviveRestart(bool allModes)
    {
        string directory = Directory.CreateTempSubdirectory("PerformixClockReset-").FullName;
        using var gate = new SemaphoreSlim(1, 1);
        try
        {
            var clocks = new Clocks();
            string path = Path.Combine(directory, ConfigurationService.ConfigFileName);
            var vm = CreateResetVm(clocks, path, gate);
            var plan = new MainViewModel.GpuClockResetPlan(1, allModes ? null : (byte)0, allModes, applyNow: false);
            var result = await vm.ResetGpuClockOffsetsAsync(plan);
            Assert.IsTrue(result.Saved, result.Status);
            Assert.IsFalse(result.Applied);
            Assert.AreEqual(0, clocks.Reads);
            Assert.AreEqual(0, clocks.Writes);
            var profiles = Profiles(new ConfigurationService(path).GetSnapshot().Tuning);
            for (int i = 0; i < profiles.Length; i++)
            {
                bool cleared = allModes || i == 1;
                Assert.AreEqual(!cleared, profiles[i].ApplyGpuClockOffsets);
                Assert.AreEqual<int?>(cleared ? null : (i + 1) * 5, profiles[i].GpuCoreClockOffsetMhz);
                Assert.AreEqual<int?>(cleared ? null : (i + 1) * 100, profiles[i].GpuMemoryClockOffsetMhz);
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    [DataRow(true, true)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    public async Task LiveReset_ReportsHardwareAndStorageFailuresSeparately(bool driverOk, bool storeOk)
    {
        string directory = Directory.CreateTempSubdirectory("PerformixClockReset-").FullName;
        using var gate = new SemaphoreSlim(1, 1);
        try
        {
            var clocks = new Clocks { Success = driverOk };
            string path = Path.Combine(directory, ConfigurationService.ConfigFileName);
            var vm = CreateResetVm(clocks, path, gate);
            if (!storeOk)
            {
                File.Delete(path);
                Directory.CreateDirectory(path); // File.Move cannot replace a directory.
            }
            var result = await vm.ResetGpuClockOffsetsAsync();
            Assert.AreEqual(driverOk, result.Applied);
            Assert.AreEqual(driverOk && storeOk, result.Saved);
            Assert.AreEqual(driverOk && storeOk, result.Success);
            Assert.AreEqual(1, clocks.Writes);
            Assert.AreEqual(new GpuClockOffsets(0, 0), clocks.Applied);
            Assert.AreEqual(1, gate.CurrentCount);
            var tuning = vm.TuningConfigurationStore!.GetSnapshot().Tuning;
            Assert.AreEqual(!result.Saved, tuning.Balanced.ApplyGpuClockOffsets);
            Assert.AreEqual(25, tuning.Turbo.GpuCoreClockOffsetMhz);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public void SwitchOff_SkipsCapabilityQueriesAndWritesEvenWithSavedOffsets()
    {
        var clocks = new Clocks();
        var vm = Create(new() { GpuCoreClockOffsetMhz = 400, GpuMemoryClockOffsetMhz = 3000 }, clocks);
        Assert.IsTrue(vm.ApplySavedDriverTuning(1).Success);
        Assert.AreEqual(0, clocks.Reads);
        Assert.AreEqual(0, clocks.Writes);
    }

    [TestMethod]
    public void ClockOnlyProfile_Applies500CoreAndFirmwareMemoryRangeWithoutDriverWrites()
    {
        var clocks = new Clocks();
        var vm = Create(new() { ApplyGpuClockOffsets = true, GpuCoreClockOffsetMhz = 500, GpuMemoryClockOffsetMhz = 3000 }, clocks);
        vm.DriverTuningExecutor = _ => throw new Exception("No CPU/power writes expected");
        Assert.IsTrue(vm.ApplySavedDriverTuning(1).Success);
        Assert.AreEqual(new GpuClockOffsets(500, 3000), clocks.Applied);
    }

    [TestMethod]
    [DataRow(501, 0)] [DataRow(0, 3201)] [DataRow(-201, 0)] [DataRow(-1, 0)] [DataRow(0, -1)]
    public void InvalidOffsets_AreRejectedBeforeCpuWrites(int core, int memory)
    {
        var clocks = new Clocks();
        var vm = Create(new() { ApplyGpuClockOffsets = true, GpuCoreClockOffsetMhz = core, GpuMemoryClockOffsetMhz = memory,
            ApplyCpuLimits = true, CpuPl1Watts = 45, CpuPl2Watts = 80, TauSeconds = 56 }, clocks);
        vm.DriverTuningExecutor = _ => throw new Exception("Invalid clocks must fail preflight");
        Assert.IsFalse(vm.ApplySavedDriverTuning(1).Success);
        Assert.AreEqual(0, clocks.Writes);
    }

    [TestMethod]
    public void ClockFailure_IsNotReportedAsSuccessfulTuning()
    {
        var clocks = new Clocks { Success = false };
        var vm = Create(new() { ApplyGpuClockOffsets = true, GpuCoreClockOffsetMhz = 100, GpuMemoryClockOffsetMhz = 200 }, clocks);
        var result = vm.ApplySavedDriverTuning(1);
        Assert.IsFalse(result.Success);
        Assert.AreEqual("readback mismatch", result.Status);
    }

    [TestMethod]
    public void MissingClockValues_DoNotInventZeroOffsets()
    {
        var clocks = new Clocks();
        var vm = Create(new() { ApplyGpuClockOffsets = true }, clocks);
        Assert.IsFalse(vm.ApplySavedDriverTuning(1).Success);
        Assert.AreEqual(0, clocks.Reads);
        Assert.AreEqual(0, clocks.Writes);
    }

    [TestMethod]
    public void DriverFailure_AfterClocksStillReportsFailure()
    {
        // Clocks apply before watts/CPU so a clock miss never leaves driver limits already written.
        var clocks = new Clocks();
        var vm = Create(new() { ApplyGpuClockOffsets = true, GpuCoreClockOffsetMhz = 100, GpuMemoryClockOffsetMhz = 200,
            ApplyCpuLimits = true, CpuPl1Watts = 45, CpuPl2Watts = 80, TauSeconds = 56 }, clocks);
        vm.DriverTuningExecutor = _ => new(false, "CPU readback failed");
        Assert.IsFalse(vm.ApplySavedDriverTuning(1).Success);
        Assert.AreEqual(1, clocks.Writes);
    }

    [TestMethod]
    public async Task SaveAllSwitchesOff_PersistsSkipWithoutAnyClockAccess()
    {
        string directory = Path.Combine(Path.GetTempPath(), "PreySenseClock-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var clocks = new Clocks();
            var vm = Create(new(), clocks);
            typeof(MainViewModel).GetField("_isHardwareTuningEnabled", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(vm, true);
            vm.TuningConfigurationStore = new ConfigurationService(Path.Combine(directory, "preysense.json"));
            vm.TuningConfigurationStore.Update(cfg => {
                cfg.Tuning.Balanced.ApplyGpuClockOffsets = true;
                cfg.Tuning.Balanced.GpuCoreClockOffsetMhz = 100;
                cfg.Tuning.Balanced.GpuMemoryClockOffsetMhz = 3000;
            });
            Assert.IsTrue(await vm.ApplyTuningProfileAsync(1, 0, 0, 0, new(0, 0, 0), persist: true,
                applyCpuLimits: false, applyGpuLimits: false));
            var saved = vm.TuningConfigurationStore.GetCurrent().Tuning.Balanced;
            Assert.IsFalse(saved.ApplyGpuClockOffsets);
            Assert.AreEqual(3000, saved.GpuMemoryClockOffsetMhz);
            Assert.AreEqual(0, clocks.Reads);
            Assert.AreEqual(0, clocks.Writes);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public void NativeRanges_RoundInwardAndCapOnlyCore()
    {
        Assert.AreEqual(new GpuClockRange(-199, 500), GpuClockRange.FromKilohertz(-199999, 999999, 500));
        Assert.AreEqual(new GpuClockRange(-499, 3299), GpuClockRange.FromKilohertz(-499999, 3299999));
        Assert.IsFalse(new GpuClockTuningState(new(0, 1000), new(0, 5000), default).Allows(new(501, 0)));
    }

    [TestMethod]
    public void SliderSteps_StayZeroAlignedAndInsideFirmwareLimits()
    {
        var core = new GpuClockRange(0, 500);
        Assert.AreEqual(new GpuClockRange(0, 500), core.ForStep(5));
        Assert.AreEqual(500, core.Snap(503, 5));
        Assert.AreEqual(0, core.Snap(-3, 5));
        var memory = new GpuClockRange(-950, 4450);
        Assert.AreEqual(new GpuClockRange(-900, 4400), memory.ForStep(100));
        Assert.AreEqual(4400, memory.Snap(4500, 100));
        Assert.AreEqual(0, memory.Snap(0, 100));
    }

    [TestMethod]
    public void Turbo_DefaultsToAcerStockOffsetsDisabled()
    {
        var turbo = new PreySenseConfig().Tuning.Turbo;
        Assert.IsFalse(turbo.ApplyGpuClockOffsets);
        Assert.AreEqual(100, turbo.GpuCoreClockOffsetMhz);
        Assert.AreEqual(200, turbo.GpuMemoryClockOffsetMhz);
        Assert.IsFalse(turbo.HasValues);
    }

    [TestMethod]
    public void Json_DefaultsToOffAndNullAndPreservesLargeMemoryOffset()
    {
        var empty = new ModeTuningConfig();
        Assert.IsFalse(empty.ApplyGpuClockOffsets);
        Assert.IsNull(empty.GpuCoreClockOffsetMhz);
        Assert.IsNull(empty.GpuMemoryClockOffsetMhz);
        var restored = JsonSerializer.Deserialize<ModeTuningConfig>(JsonSerializer.Serialize(new ModeTuningConfig {
            ApplyGpuClockOffsets = true, GpuCoreClockOffsetMhz = 450, GpuMemoryClockOffsetMhz = 3000 }))!;
        Assert.IsTrue(restored.HasValues);
        Assert.AreEqual(3000, restored.GpuMemoryClockOffsetMhz);
    }

    [TestMethod]
    [DataRow(-1, 0)] [DataRow(0, -1)]
    public void Configuration_RejectsNegativeOffsets(int core, int memory)
    {
        var config = new PreySenseConfig();
        config.Tuning.Balanced.GpuCoreClockOffsetMhz = core;
        config.Tuning.Balanced.GpuMemoryClockOffsetMhz = memory;
        Assert.Throws<ArgumentOutOfRangeException>(() => ConfigurationService.Validate(config));
    }

    [TestMethod]
    [DataRow(0x4649)] [DataRow(0x4641)] [DataRow(0x4621)]
    [DataRow(0x4601)] [DataRow(0x4660)] [DataRow(0x4668)]
    public void AlderLakeHostBridges_AreAcceptedOnlyForIntel(int device)
    {
        Assert.IsTrue(PreySenseDriverBackend.IsSupportedHostBridge(((uint)device << 16) | 0x8086));
        Assert.IsFalse(PreySenseDriverBackend.IsSupportedHostBridge(((uint)device << 16) | 0x1022));
    }
}
