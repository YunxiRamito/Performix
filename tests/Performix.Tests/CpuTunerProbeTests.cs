using System.ComponentModel;
using System.ServiceProcess;
using PreySense.Core.Diagnostics;

namespace PreySense.Tests;

[TestClass]
public sealed class CpuTunerProbeTests
{
    [TestMethod]
    [DataRow("XtuService", false)]
    [DataRow("XTU3SERVICE", false)]
    [DataRow("PerfTune", true)]
    [DataRow("xtuui", true)]
    [DataRow("XtuUiLauncher", true)]
    [DataRow("XTUCLI", true)]
    public void InteractiveClientIsSeparateFromService(string process, bool expected) =>
        Assert.AreEqual(expected, CpuTunerProbe.IsXtuClient(process));

    [TestMethod]
    public void NamedClientProbeDoesNotTreatDenialAsClearance()
    {
        Assert.AreEqual("ThrottleStop", CpuTunerGuard.Check(name => name == "ThrottleStop", () => throw new AssertFailedException()));
        Assert.AreEqual(CpuTunerGuard.Clear, CpuTunerGuard.Check(name => name == "XtuService", () => CpuTunerGuard.Clear));
        Assert.AreEqual(CpuTunerGuard.Unknown, CpuTunerGuard.Check(_ => throw new UnauthorizedAccessException(), () => CpuTunerGuard.Clear));
        Assert.AreEqual("XtuCLI", CpuTunerGuard.Check(name => name == "ThrottleStop"
            ? throw new UnauthorizedAccessException() : name == "XtuCLI", () => CpuTunerGuard.Clear));
        Assert.AreEqual("ThrottleStop", CpuTunerGuard.Check(_ => false, () => "ThrottleStop"));
        Assert.AreEqual(CpuTunerGuard.Unknown, CpuTunerGuard.Check(_ => false, () => throw new System.TimeoutException()));
        Assert.AreEqual(CpuTunerGuard.Unknown, CpuTunerGuard.Check(_ => false, () => "invalid"));
    }

    [TestMethod]
    [DataRow(false, false, "unknown")]
    [DataRow(true, false, "unknown")]
    [DataRow(false, true, "unknown")]
    [DataRow(true, true, "clear")]
    public void SelfAloneDoesNotProveThatTheHostProcessListIsVisible(bool self, bool service, string expected) =>
        Assert.AreEqual(expected, CpuTunerGuard.NegativeInventory(self, service));

    [TestMethod]
    public void ProcessEnumerationKeepsPositiveEvidenceOnFailure()
    {
        static IEnumerable<(string? Name, string? Path)> Denied(bool partial)
        {
            if (partial) yield return ("ThrottleStop", null);
            throw new UnauthorizedAccessException();
        }

        var absent = CpuTunerProbe.ReadProcesses([("XtuService", null)]);
        Assert.IsFalse(absent.ThrottleStop);
        Assert.IsFalse(absent.Xtu);
        var failed = CpuTunerProbe.ReadProcesses(Denied(false));
        Assert.IsNull(failed.ThrottleStop);
        Assert.IsNull(failed.Xtu);
        var partial = CpuTunerProbe.ReadProcesses(Denied(true));
        Assert.IsTrue(partial.ThrottleStop);
        Assert.IsNull(partial.Path);
        Assert.IsNull(partial.Xtu);
        var hiddenName = CpuTunerProbe.ReadProcesses([(null, null), ("PerfTune", null)]);
        Assert.IsNull(hiddenName.ThrottleStop);
        Assert.IsTrue(hiddenName.Xtu);
    }

    [TestMethod]
    public void MissingOrStoppedXtuServiceDiffersFromAccessDenied()
    {
        Assert.IsTrue(CpuTunerProbe.IsXtuServiceRunning(() => ServiceControllerStatus.Running));
        Assert.IsFalse(CpuTunerProbe.IsXtuServiceRunning(() => ServiceControllerStatus.Stopped));
        Assert.IsFalse(CpuTunerProbe.IsXtuServiceRunning(() =>
            throw new InvalidOperationException("Missing", new Win32Exception(1060))));
        Assert.IsNull(CpuTunerProbe.IsXtuServiceRunning(() =>
            throw new InvalidOperationException("Denied", new Win32Exception(5))));
        Assert.IsNull(CpuTunerProbe.IsXtuServiceRunning(() => throw new System.TimeoutException()));
    }

    [TestMethod]
    public void IncompleteStartupScanNeverReportsAbsenceOrDisabled()
    {
        static IEnumerable<(string? Path, bool? Enabled)> Denied(bool partial)
        {
            if (partial) yield return ("disabled", false);
            throw new UnauthorizedAccessException();
        }

        var missing = CpuTunerProbe.FindStartup([], () => TimeSpan.Zero);
        Assert.IsFalse(missing.Found);
        Assert.IsNull(missing.Enabled);
        Assert.IsNull(CpuTunerProbe.FindStartup(Denied(false), () => TimeSpan.Zero).Found);
        var denied = CpuTunerProbe.FindStartup(Denied(true), () => TimeSpan.Zero);
        Assert.IsTrue(denied.Found);
        Assert.AreEqual("disabled", denied.Path);
        Assert.IsNull(denied.Enabled);
        Assert.IsNull(CpuTunerProbe.FindStartup([], () => TimeSpan.FromSeconds(3)).Found);
        Assert.IsNull(CpuTunerProbe.FindStartup(
            Enumerable.Repeat<(string?, bool?)>(default, 1025), () => TimeSpan.Zero).Found);
        int checks = 0;
        var late = CpuTunerProbe.FindStartup([("first", false), ("second", true)],
            () => checks++ == 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(4));
        Assert.IsTrue(late.Found);
        Assert.IsNull(late.Enabled);
    }

    [TestMethod]
    public void CompletedStartupScanPrefersEnabledOverUnknownOverDisabled()
    {
        var disabled = CpuTunerProbe.FindStartup([("first", false)], () => TimeSpan.Zero);
        Assert.IsTrue(disabled.Found);
        Assert.IsFalse(disabled.Enabled);
        var uncertain = CpuTunerProbe.FindStartup([("first", false), ("second", null)], () => TimeSpan.Zero);
        Assert.IsTrue(uncertain.Found);
        Assert.IsNull(uncertain.Enabled);
        var enabled = CpuTunerProbe.FindStartup([("first", null), ("second", true)], () => TimeSpan.Zero);
        Assert.IsTrue(enabled.Found);
        Assert.IsTrue(enabled.Enabled);
        Assert.AreEqual("second", enabled.Path);
    }

    [TestMethod]
    public void StartupUsesTheActionAndBothEnabledFlags()
    {
        const string path = @"E:\工具\Throttle Stop\THROTTLESTOP.exe";
        Assert.AreEqual(path, CpuTunerProbe.ThrottleStopAction($" \"{path}\" "));
        Assert.IsNull(CpuTunerProbe.ThrottleStopAction(@"E:\OtherThrottleStop.exe"));
        Assert.IsNull(CpuTunerProbe.ThrottleStopAction("cmd.exe"));
        Assert.IsNull(CpuTunerProbe.ThrottleStopAction("ThrottleStop.exe.bak"));
        var daily = CpuTunerProbe.SelectStartup(default, path, true, "MSFT_TaskDailyTrigger", true);
        Assert.IsNull(daily.Path);
        var disabled = CpuTunerProbe.SelectStartup(daily, path, false, "MSFT_TaskLogonTrigger", true);
        Assert.AreEqual(path, disabled.Path);
        Assert.IsFalse(disabled.Enabled);
        var triggerOff = CpuTunerProbe.SelectStartup(default, path, true, "MSFT_TaskBootTrigger", false);
        Assert.IsFalse(triggerOff.Enabled);
        var unknown = CpuTunerProbe.SelectStartup(disabled, path, null, "MSFT_TaskBootTrigger", true);
        Assert.IsNull(unknown.Enabled);
        var enabled = CpuTunerProbe.SelectStartup(unknown, "second", true, "MSFT_TaskLogonTrigger", true);
        Assert.IsTrue(enabled.Enabled);
        Assert.AreEqual("second", enabled.Path);
    }

    [TestMethod]
    [DataRow(@"\\server\share\ThrottleStop.exe")]
    [DataRow(@"\\?\C:\ThrottleStop.exe")]
    [DataRow(@"..\ThrottleStop.exe")]
    [DataRow(@"C:ThrottleStop.exe")]
    public void DoesNotFollowRemoteDeviceOrRelativePaths(string path) =>
        Assert.IsFalse(CpuTunerProbe.ReadConfig(new(), path).HasConfig);

    [TestMethod]
    public void MissingPathOrUnreadableConfigCannotEstablishSavedSettings()
    {
        var unknown = CpuTunerProbe.ReadConfig(new(), null);
        Assert.IsNull(unknown.HasConfig);
        Assert.IsNull(unknown.ThrottleStopRunning);
        Assert.IsNull(unknown.HasVoltageSettings);
        Assert.IsNull(unknown.HasPowerSettings);

        var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,
            $"CpuTunerProbe-{Guid.NewGuid():N}")).FullName;
        string ini = Path.Combine(folder, "ThrottleStop.ini");
        try
        {
            File.WriteAllText(ini, "[ThrottleStop]\nFIVRVoltage00=0\n");
            using var held = File.Open(ini, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var locked = CpuTunerProbe.ReadConfig(new(), Path.Combine(folder, "ThrottleStop.exe"));
            Assert.IsTrue(locked.HasConfig);
            Assert.IsNull(locked.HasVoltageSettings);
            Assert.IsNull(locked.HasPowerSettings);
        }
        finally
        {
            File.Delete(ini);
            Directory.Delete(folder);
        }
    }

    [TestMethod]
    [DataRow("PowerIcon=1\nFIVRRowHeight=2\n;FIVRVoltage00=1\nPowerLimitEAX0=\n", false, false)]
    [DataRow("fivrvoltage00 = 0\nUnlockVoltage00=0\n", true, false)]
    [DataRow("PowerLimitEDX0=0\nPowerLimitEAX3=0\n", false, true)]
    [DataRow("FIVRVoltage53=123\nPL1=45\nPL2=80\n", true, true)]
    public void ReportsOnlySavedKeyPresence(string lines, bool voltage, bool power)
    {
        string folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,
            $"CpuTunerProbe-{Guid.NewGuid():N}")).FullName;
        string ini = Path.Combine(folder, "ThrottleStop.ini");
        try
        {
            string exe = Path.Combine(folder, "ThrottleStop.exe");
            Assert.IsFalse(CpuTunerProbe.ReadConfig(new(), exe).HasConfig);
            File.WriteAllText(ini, "[ThrottleStop]\n" + lines);
            var status = CpuTunerProbe.ReadConfig(new() { ThrottleStopRunning = false }, exe);
            Assert.IsTrue(status.HasConfig);
            Assert.AreEqual(voltage, status.HasVoltageSettings);
            Assert.AreEqual(power, status.HasPowerSettings);
            Assert.IsFalse(status.ThrottleStopRunning);
            Assert.AreEqual("[ThrottleStop]\n" + lines, File.ReadAllText(ini));
        }
        finally
        {
            File.Delete(ini);
            Directory.Delete(folder);
        }
    }
}
