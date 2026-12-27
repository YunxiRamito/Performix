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
    public void InteractiveClientIsSeparateFromService(string process, bool expected) =>
        Assert.AreEqual(expected, CpuTunerProbe.IsXtuClient(process));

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
            var status = CpuTunerProbe.ReadConfig(new(), exe);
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
