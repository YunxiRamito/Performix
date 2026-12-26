using System.Reflection;
using System.Runtime.CompilerServices;
using PreySense.Core.Services;
using PreySense.Frontend.ViewModels;
using PreySense.Mode;

namespace PreySense.Tests;

[TestClass]
public class FanModeRuntimeTests
{
    // Skip the UI constructor, which starts real hotkey watchers and startup work.
    // Supply only the state used by the fan controller, backed entirely by a fake.
    private static MainViewModel Create(RecordingFans hardware)
    {
        var vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        Set(vm, "_hw", hardware);
        Set(vm, "_dispatcher", System.Windows.Threading.Dispatcher.CurrentDispatcher);
        Set(vm, "_fanControlGate", new object());
        Set(vm, "_fanFollower", new FanCurveFollower());
        Set(vm, "_fanScheduler", new FanScheduler());
        Set(vm, "_readForegroundProcess", (Func<string?>)(() => null));
        return vm;
    }
    private static FanStage[] FixedDutyStages(int cpuPercent, int gpuPercent)
    {
        int cpuRpm = cpuPercent * FanStage.CpuMaxRpm / 100;
        int gpuRpm = gpuPercent * FanStage.GpuMaxRpm / 100;
        var stages = new FanStage[FanCurveProfile.StageCount];
        for (int i = 0; i < stages.Length; i++)
        {
            stages[i] = new FanStage
            {
                CpuRiseC = FanStage.DisabledTripCelsius,
                CpuFallC = FanStage.DisabledTripCelsius,
                GpuRiseC = FanStage.DisabledTripCelsius,
                GpuFallC = FanStage.DisabledTripCelsius,
                CpuTargetRpm = cpuRpm,
                GpuTargetRpm = gpuRpm
            };
        }
        return stages;
    }
    private static void Set(object target, string field, object value) =>
        target.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(target, value);
    private static void Run(MainViewModel vm, string method, params object?[] args) =>
        typeof(MainViewModel).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, args);
    // ProcessFanCurves carries optional load/RPM arguments that reflection will not fill in.
    private static void Process(MainViewModel vm, HardwareTelemetry telemetry) =>
        Run(vm, "ProcessFanCurves", telemetry, null, null, null, null);
    private static void Select(MainViewModel vm, FanControlMode mode)
    {
        Run(vm, "ResetFanFollower");
        Set(vm, "_runningFanProfileMode", (byte)1);
        Set(vm, "_fanBoundProfileMode", (byte)1);
        Set(vm, "_runningFanProfile", new FanCurveProfile
        {
            ControlMode = mode,
            Stages = FixedDutyStages(40, 50)
        });
    }
    [TestMethod]
    public void MaxOperatesIndependentlyAndReturnsToAutoWithoutRepeatedWrites()
    {
        var hardware = new RecordingFans();
        var vm = Create(hardware);
        Select(vm, FanControlMode.Max);
        Process(vm, hardware.GetCurrentTelemetry());
        Process(vm, hardware.GetCurrentTelemetry());
        CollectionAssert.AreEqual(new[] { "mode:1" }, hardware.Calls);
        Assert.AreEqual(100, vm.AppliedCpuFanPercent);
        Select(vm, FanControlMode.Auto);
        Process(vm, hardware.GetCurrentTelemetry());
        Process(vm, hardware.GetCurrentTelemetry());
        CollectionAssert.AreEqual(new[] { "mode:1", "mode:0" }, hardware.Calls);
        Assert.IsNull(vm.AppliedCpuFanPercent);
    }
    [TestMethod]
    public void CustomTargetsAreIndependentOfMaxAndReleaseOnExit()
    {
        var hardware = new RecordingFans();
        var vm = Create(hardware);
        Select(vm, FanControlMode.Max);
        Process(vm, hardware.GetCurrentTelemetry());
        Select(vm, FanControlMode.Custom);
        Process(vm, hardware.GetCurrentTelemetry());
        Process(vm, hardware.GetCurrentTelemetry());
        Assert.AreEqual(50, vm.AppliedCpuFanPercent);
        Assert.AreEqual(50, vm.AppliedGpuFanPercent);
        Run(vm, "ReleaseCustomFans");
        CollectionAssert.AreEqual(new[] { "mode:1", "curve:50/50", "mode:0" }, hardware.Calls);
        Assert.IsNull(vm.AppliedGpuFanPercent);
    }
    [TestMethod]
    public void HotSamplesUseSavedCurveAndMissingSamplesDoNotSwitchToAuto()
    {
        var hardware = new RecordingFans();
        var vm = Create(hardware);
        Select(vm, FanControlMode.Custom);
        var normal = hardware.GetCurrentTelemetry();
        Process(vm, normal with { CpuTemp = 99, GpuTemp = 90 });   // at/above the safety caps → 100 %
        Process(vm, normal with { CpuTemp = -1, GpuTemp = -1 });   // missing samples → hold, no Auto
        Process(vm, normal);
        CollectionAssert.AreEqual(new[] { "curve:100/100", "curve:50/50" }, hardware.Calls,
            "Hot samples hit the safety cap, then control returns to the saved curve; missing samples never fall back to Auto.");
        Assert.AreEqual(0, hardware.PowerModeReads);
        Assert.AreEqual(50, vm.AppliedCpuFanPercent);
    }

    [TestMethod]
    public void FailedFanWriteDoesNotFallbackOrRetryUntilExplicitReset()
    {
        var hardware = new RecordingFans { FailWrites = true };
        var vm = Create(hardware);
        Select(vm, FanControlMode.Custom);
        for (int i = 0; i < 10; i++)
            Process(vm, hardware.GetCurrentTelemetry());
        CollectionAssert.AreEqual(new[] { "curve:50/50" }, hardware.Calls);
        Assert.IsNull(vm.AppliedCpuFanPercent);
        hardware.FailWrites = false;
        Select(vm, FanControlMode.Custom);
        Process(vm, hardware.GetCurrentTelemetry());
        Assert.HasCount(2, hardware.Calls);
        Assert.AreEqual(50, vm.AppliedCpuFanPercent);
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task FailedMaxWriteIsReportedByApplyInsteadOfClaimingSuccess()
    {
        var store = PreySense.Core.Configuration.ConfigurationService.Instance;
        var original = store.GetCurrent();
        var hardware = new RecordingFans { FailWrites = true };
        var vm = Create(hardware);
        try
        {
            store.Update(config => config.Fans.Balanced.ControlMode = (int)FanControlMode.Max);
            await Assert.ThrowsAsync<InvalidOperationException>(() => vm.ApplyFanProfileAsync());
            CollectionAssert.AreEqual(new[] { "mode:1" }, hardware.Calls);
            for (int i = 0; i < 5; i++) Process(vm, hardware.GetCurrentTelemetry());
            CollectionAssert.AreEqual(new[] { "mode:1" }, hardware.Calls);
        }
        finally { Run(vm, "DisposeFanTelemetry"); store.Save(original); }
    }

    [TestMethod]
    public void AutoFanWriteFailsImmediatelyWithoutTransientRetries()
    {
        var hardware = new RecordingFans { FailWrites = true };
        var vm = Create(hardware);
        Select(vm, FanControlMode.Auto);
        for (int i = 0; i < 5; i++)
            Process(vm, hardware.GetCurrentTelemetry());
        CollectionAssert.AreEqual(new[] { "mode:0" }, hardware.Calls);
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(0)]
    public void CustomControlWritesFromCpuTemperatureWhenGpuIsAsleep(int gpuTemperature)
    {
        var hardware = new RecordingFans();
        var vm = Create(hardware);
        Select(vm, FanControlMode.Custom);
        var temperatures = hardware.GetCurrentTelemetry() with { CpuTemp = 78, GpuTemp = gpuTemperature, CpuRpm = -1, GpuRpm = -1 };
        Process(vm, temperatures);
        Process(vm, temperatures);
        CollectionAssert.AreEqual(new[] { "curve:50/50" }, hardware.Calls);
        Assert.AreEqual(0, hardware.PowerModeReads);
    }

    [TestMethod]
    [DoNotParallelize]
    public void ForegroundBindingsWakeCurveFromAutoAndReturnToAutoWhenCleared()
    {
        var store = PreySense.Core.Configuration.ConfigurationService.Instance;
        var original = store.GetCurrent();
        var hardware = new RecordingFans();
        var vm = Create(hardware);
        long now = 1;
        string foreground = "desktop.exe";
        Set(vm, "_readForegroundProcess", (Func<string?>)(() => foreground));
        TelemetryCoordinator.Reset();
        try
        {
            store.Update(cfg =>
            {
                cfg.Fans.ForegroundBindings.Clear();
                cfg.Fans.Balanced.ControlMode = (int)FanControlMode.Auto;
                cfg.Fans.Performance.ControlMode = (int)FanControlMode.Curve;
                cfg.Fans.Performance.SchedulerClosedLoopEnabled = true;
            });
            int reads = 0;
            TelemetryCoordinator.ConfigureMetricSampler((_, _) =>
            {
                reads++;
                return TelemetrySnapshot.Empty with
                {
                    IsValid = true, IsFanOnly = true, CpuTemp = 62, GpuTemp = 55, ThermalTimestampTicks = now
                };
            }, () => now);
            Run(vm, "RestoreFanMode");
            Assert.IsFalse(TelemetryCoordinator.HasActiveDemand);
            vm.SaveForegroundFanBindings(new Dictionary<string, byte> { ["game.exe"] = 4 });
            Assert.AreEqual(TelemetryDemand.ForegroundFanBindings, TelemetryCoordinator.ActiveDemand);
            TelemetryCoordinator.RunMasterCycle();
            Assert.AreEqual(0, reads);
            CollectionAssert.AreEqual(new[] { "mode:0" }, hardware.Calls);

            foreground = "GAME.EXE";
            now += System.Diagnostics.Stopwatch.Frequency;
            TelemetryCoordinator.RunMasterCycle();
            Assert.AreEqual(1, reads);
            Assert.AreEqual(TelemetryMetrics.Temperatures | TelemetryMetrics.CpuFanRpm | TelemetryMetrics.GpuFanRpm,
                TelemetryCoordinator.RequestedMetrics);
            Assert.IsNotNull(vm.AppliedCpuFanPercent);

            vm.SaveForegroundFanBindings(new Dictionary<string, byte>());
            now += System.Diagnostics.Stopwatch.Frequency;
            TelemetryCoordinator.RunMasterCycle();
            Assert.AreEqual("mode:0", hardware.Calls.Last());
            Assert.IsNull(vm.AppliedCpuFanPercent);
            Assert.IsFalse(TelemetryCoordinator.HasActiveDemand, "No binding or curve remains.");
            Assert.AreEqual(1, reads);
            Assert.AreEqual(1, hardware.PowerModeReads);
        }
        finally { Run(vm, "DisposeFanTelemetry"); TelemetryCoordinator.Reset(); store.Save(original); }
    }

    [TestMethod]
    [DoNotParallelize]
    public void ForegroundMaxKeepsWatchingWithoutSensorsAndRestoresBaseCurveOnExit()
    {
        var store = PreySense.Core.Configuration.ConfigurationService.Instance;
        var original = store.GetCurrent();
        var hardware = new RecordingFans();
        var vm = Create(hardware);
        string? foreground = "game.exe";
        Set(vm, "_readForegroundProcess", (Func<string?>)(() => foreground));
        TelemetryCoordinator.Reset();
        try
        {
            store.Update(cfg =>
            {
                cfg.Fans.Balanced.ControlMode = (int)FanControlMode.Curve;
                cfg.Fans.Balanced.SchedulerClosedLoopEnabled = false;
                cfg.Fans.Turbo.ControlMode = (int)FanControlMode.Max;
            });
            vm.SaveForegroundFanBindings(new Dictionary<string, byte> { ["game.exe"] = 5 });
            Run(vm, "RestoreFanMode");
            TelemetryCoordinator.RunMasterCycle();
            Assert.AreEqual(TelemetryMetrics.None, TelemetryCoordinator.RequestedMetrics);
            Assert.AreEqual(TelemetryDemand.ForegroundFanBindings, TelemetryCoordinator.ActiveDemand);
            CollectionAssert.AreEqual(new[] { "mode:1" }, hardware.Calls);

            foreground = null;
            TelemetryCoordinator.RunMasterCycle();
            Assert.AreEqual(TelemetryMetrics.Temperatures, TelemetryCoordinator.RequestedMetrics);
            Process(vm, hardware.GetCurrentTelemetry());
            StringAssert.StartsWith(hardware.Calls.Last(), "curve:");
            Assert.AreEqual(1, hardware.PowerModeReads);

            Run(vm, "ReleaseCustomFans");
            foreground = "game.exe";
            TelemetryCoordinator.RunMasterCycle();
            Assert.AreEqual("mode:0", hardware.Calls.Last());
            Assert.IsFalse(TelemetryCoordinator.HasActiveDemand);
        }
        finally { Run(vm, "DisposeFanTelemetry"); TelemetryCoordinator.Reset(); store.Save(original); }
    }

    [TestMethod]
    [DoNotParallelize]
    public void OnlyCustomControlSubscribesToSharedTemperatureSamples()
    {
        TelemetryCoordinator.Reset();
        var hardware = new RecordingFans();
        var vm = Create(hardware);
        try
        {
            int samples = 0;
            TelemetryCoordinator.ConfigureSampler(() =>
            {
                samples++;
                return TelemetrySnapshot.Empty with { CpuTemp = 78, GpuTemp = -1, IsValid = true, IsFanOnly = true };
            });
            Select(vm, FanControlMode.Auto);
            Run(vm, "UpdateFanDemand");
            TelemetryCoordinator.Poll();
            Assert.AreEqual(0, samples);
            Select(vm, FanControlMode.Custom);
            Run(vm, "UpdateFanDemand");
            Assert.AreEqual(TelemetryMetrics.Temperatures, TelemetryCoordinator.RequestedMetrics);
            TelemetryCoordinator.Poll();
            Assert.AreEqual(1, samples);
            CollectionAssert.AreEqual(new[] { "curve:50/50" }, hardware.Calls);
            Select(vm, FanControlMode.Curve);
            Run(vm, "UpdateFanDemand");
            Assert.AreEqual(TelemetryMetrics.Temperatures, TelemetryCoordinator.RequestedMetrics);
            Select(vm, FanControlMode.Max);
            Run(vm, "UpdateFanDemand");
            Assert.AreEqual(TelemetryMetrics.None, TelemetryCoordinator.RequestedMetrics);
        }
        finally { Run(vm, "DisposeFanTelemetry"); TelemetryCoordinator.Reset(); }
    }

    [TestMethod]
    [DoNotParallelize]
    public void CurveControlSubscribesAndSamplesSharedTemperatures()
    {
        TelemetryCoordinator.Reset();
        var hardware = new RecordingFans();
        var vm = Create(hardware);
        try
        {
            int samples = 0;
            TelemetryCoordinator.ConfigureSampler(() =>
            {
                samples++;
                return TelemetrySnapshot.Empty with { CpuTemp = 78, GpuTemp = 72, IsValid = true, IsFanOnly = true };
            });
            Select(vm, FanControlMode.Curve);
            Run(vm, "UpdateFanDemand");
            Assert.AreEqual(TelemetryMetrics.Temperatures, TelemetryCoordinator.RequestedMetrics);
            TelemetryCoordinator.Poll();
            Assert.AreEqual(1, samples);
            Assert.IsNotEmpty(hardware.Calls);
        }
        finally { Run(vm, "DisposeFanTelemetry"); TelemetryCoordinator.Reset(); }
    }

    [TestMethod]
    [DoNotParallelize]
    public void SavingADraftKeepsTheCurrentCurveFollowingTemperature()
    {
        var store = PreySense.Core.Configuration.ConfigurationService.Instance;
        var original = store.GetCurrent();
        var hardware = new RecordingFans();
        var vm = Create(hardware);
        TelemetryCoordinator.Reset();
        try
        {
            Select(vm, FanControlMode.Custom);
            Run(vm, "UpdateFanDemand");
            var draft = FanCurveProfile.CreateDefault(1);
            draft.ControlMode = FanControlMode.Auto;
            vm.SaveFanProfile(1, draft);
            Assert.AreEqual(FanControlMode.Auto, vm.LoadFanProfile(1).ControlMode);
            Assert.AreEqual(TelemetryMetrics.Temperatures, TelemetryCoordinator.RequestedMetrics);
            TelemetryCoordinator.ConfigureSampler(() => TelemetrySnapshot.Empty with
            {
                CpuTemp = 78, IsValid = true, IsFanOnly = true
            });
            TelemetryCoordinator.Poll();
            CollectionAssert.AreEqual(new[] { "curve:50/50" }, hardware.Calls);
        }
        finally
        {
            Run(vm, "DisposeFanTelemetry");
            TelemetryCoordinator.Reset();
            store.Save(original);
        }
    }

    [TestMethod]
    [DoNotParallelize]
    public void FailedFanSavePreservesTheCommittedProfileAndCanBeRetried()
    {
        var store = PreySense.Core.Configuration.ConfigurationService.Instance;
        var original = store.GetCurrent();
        var vm = Create(new RecordingFans());
        try
        {
            store.Save(original);
            var draft = vm.LoadFanProfile(1);
            var priorMode = draft.ControlMode;
            draft.ControlMode = priorMode == FanControlMode.Max ? FanControlMode.Auto : FanControlMode.Max;
            using (var locked = System.IO.File.Open(store.ConfigPath, System.IO.FileMode.Open,
                       System.IO.FileAccess.Read, System.IO.FileShare.Read))
            {
                Assert.ThrowsExactly<System.IO.IOException>(() => vm.SaveFanProfile(1, draft));
                Assert.AreEqual(priorMode, vm.LoadFanProfile(1).ControlMode);
            }
            vm.SaveFanProfile(1, draft);
            Assert.AreEqual(draft.ControlMode, vm.LoadFanProfile(1).ControlMode);
        }
        finally { store.Save(original); }
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task FailedModeReadReleasesCustomFanDemand()
    {
        TelemetryCoordinator.Reset();
        var vm = Create(new RecordingFans { ModeReadable = false });
        try
        {
            Select(vm, FanControlMode.Custom);
            Run(vm, "UpdateFanDemand");
            Assert.AreEqual(TelemetryMetrics.Temperatures, TelemetryCoordinator.RequestedMetrics);
            await Assert.ThrowsAsync<InvalidOperationException>(() => vm.ApplyFanProfileAsync());
            Assert.AreEqual(TelemetryMetrics.None, TelemetryCoordinator.RequestedMetrics);
        }
        finally { Run(vm, "DisposeFanTelemetry"); TelemetryCoordinator.Reset(); }
    }

    [TestMethod]
    [DoNotParallelize]
    public void RejectedTuningAfterPhysicalModeChange_UpdatesRunningFansWithoutRetryingFailedWrites()
    {
        var store = PreySense.Core.Configuration.ConfigurationService.Instance;
        var original = store.GetSnapshot();
        var hardware = new RecordingFans();
        var vm = Create(hardware);
        try
        {
            store.Update(cfg =>
            {
                cfg.Fans.ForegroundBindings.Clear();
                cfg.Fans.Performance.ControlMode = (int)FanControlMode.Auto;
            });
            Select(vm, FanControlMode.Max);
            Process(vm, hardware.GetCurrentTelemetry());
            Run(vm, "ReconcileFanModeAfterFailedSwitch", (byte)4);
            Assert.AreEqual((byte)4, vm.ReadFanDiagnostics()!.Value.Profile);
            CollectionAssert.AreEqual(new[] { "mode:1", "mode:0" }, hardware.Calls);

            hardware.FailWrites = true;
            Select(vm, FanControlMode.Max);
            Process(vm, hardware.GetCurrentTelemetry());
            Run(vm, "ReconcileFanModeAfterFailedSwitch", (byte)4);
            Assert.IsTrue(vm.ReadFanDiagnostics()!.Value.Paused);
            CollectionAssert.AreEqual(new[] { "mode:1", "mode:0", "mode:1" }, hardware.Calls);
        }
        finally { Run(vm, "DisposeFanTelemetry"); store.Save(original); }
    }

    [TestMethod]
    public void SwitchingCurvesReassertsLastCommandBeforeRampingToNewTarget()
    {
        var hardware = new RecordingFans();
        var vm = Create(hardware);
        Select(vm, FanControlMode.Curve);
        var sample = hardware.GetCurrentTelemetry() with { CpuTemp = 58, GpuTemp = 58 };
        Process(vm, sample);
        var initial = hardware.Calls.Single();
        Select(vm, FanControlMode.Curve);
        Set(vm, "_runningFanProfile", new FanCurveProfile
        {
            ControlMode = FanControlMode.Curve,
            Curve = new() { CpuCurve = GHelperFanCurve.Default(5), GpuCurve = GHelperFanCurve.Default(5) }
        });
        Process(vm, sample with { CpuTemp = 81, GpuTemp = 76 });
        CollectionAssert.AreEqual(new[] { initial, initial }, hardware.Calls);
    }

    [TestMethod]
    public void CurveEmergencyBypassesSwitchHoldEvenWhenOnlyGpuIsAvailable()
    {
        var hardware = new RecordingFans();
        var vm = Create(hardware);
        Select(vm, FanControlMode.Curve);
        Set(vm, "_fanWriteSuspendUntil", long.MaxValue);
        var sample = hardware.GetCurrentTelemetry() with { CpuTemp = 60, GpuTemp = 55 };
        Process(vm, sample);
        Assert.IsEmpty(hardware.Calls);
        Process(vm, sample with { CpuTemp = -1, GpuTemp = 88 });
        CollectionAssert.AreEqual(new[] { "curve:100/100" }, hardware.Calls);
    }

    private sealed class RecordingFans : MockHardwareService, IHardwareService
    {
        public List<string> Calls { get; } = new();
        public bool FailWrites { get; set; }
        public bool ModeReadable { get; init; } = true;
        public int PowerModeReads { get; private set; }
        public bool TryGetPowerMode(out byte mode) { PowerModeReads++; mode = 1; return ModeReadable; }
        public new bool SetFanMode(byte mode) { Calls.Add($"mode:{mode}"); return !FailWrites; }
        public new bool SetFanSpeeds(byte cpuPercentage, byte gpuPercentage) { Calls.Add($"curve:{cpuPercentage}/{gpuPercentage}"); return !FailWrites; }
    }
}



