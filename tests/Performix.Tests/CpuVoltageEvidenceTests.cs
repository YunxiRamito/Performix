using System.Buffers.Binary;
using PreySense.Core.Diagnostics;

namespace PreySense.Tests;

[TestClass]
public class CpuVoltageEvidenceTests
{
    [TestMethod]
    [DataRow("0xF7000000", -70.3125)]
    [DataRow("0x00000000", 0)]
    [DataRow("0x09000000", 70.3125)]
    public void SavedOffsetsUseSignedProfileOneValues(string value, double expected)
    {
        var t = CpuTunerProbe.ReadSettings(new(), new StringReader(
            $"[ThrottleStop]\nUnlockVoltage00=1\nFIVRVoltage00={value}\nUnlockVoltage20=1\nFIVRVoltage20={value}\nFIVRVoltage01=0xFF000000"));
        Assert.AreEqual(expected, t.SavedCoreMv);
        Assert.AreEqual(expected, t.SavedCacheMv);
    }

    [TestMethod]
    [DataRow("FIVRVoltage00=0xF7000000")]
    [DataRow("UnlockVoltage00=1\nFIVRVoltage00=0xF7000001")]
    [DataRow("UnlockVoltage00=1\nFIVRVoltage00=0xF7000000\nFIVRVoltage00=0x00000000")]
    [DataRow("UnlockVoltage00=0\nFIVRVoltage00=0xF7000000")]
    public void AmbiguousSavedOffsetsAreUnknown(string text) =>
        Assert.IsNull(CpuTunerProbe.ReadSettings(new(), new StringReader("[ThrottleStop]\n" + text)).SavedCoreMv);

    [TestMethod]
    public void HistoricalBootUsesObservedValuesAndDoesNotCarryAnOldErrorForward()
    {
        var now = new DateTime(2026, 12, 28, 1, 10, 0);
        const string log = "2026/09/23-10:09:36.6184|WARN] -> Control [0x0000004F|Ring Voltage Offset] has a boot value record of 0, but booted with -70; control\n" +
            "2026/09/23-10:09:36.6194|WARN] -> Control [0x00000022|CpuVoltageOffset] has a boot value record of -80, but booted with 0.0000; control\n";
        const string error = "2026/12/28-00:41:43.1373|!ERR] Platform compatibility check failure - Virtualization-based security";
        var prior = CpuXtuEvidence.Parse(new StringReader(log + error), now.AddMinutes(-10), now);
        Assert.IsNull(prior.RestrictedThisBoot);
        Assert.AreEqual(0d, prior.CoreMv);
        Assert.AreEqual(-70d, prior.CacheMv);
        Assert.AreEqual(9, prior.LogTime?.Month);
        var latest = CpuXtuEvidence.Parse(new StringReader(error), now.AddHours(-1), now);
        Assert.IsTrue(latest.RestrictedThisBoot);
        Assert.IsNull(latest.CoreMv);
        Assert.IsNull(CpuXtuEvidence.Parse(new StringReader(log + log), now.AddDays(-1), now).LogTime);
    }

    [TestMethod]
    [DataRow("", 0)]
    [DataRow(".3", 3_000_000)]
    [DataRow(".03", 300_000)]
    [DataRow(".301", 3_010_000)]
    [DataRow(".3012", 3_012_000)]
    [DataRow(".30123", 3_012_300)]
    [DataRow(".301234", 3_012_340)]
    [DataRow(".3012345", 3_012_345)]
    public void XtuParsesWholeSecondsAndVariableFractionalPrecision(string fraction, int ticks)
    {
        var second = new DateTime(2026, 12, 28, 12, 21, 22);
        string log = $"2026/12/28-12:21:22{fraction}|WARN] -> Control [0x00000022|CpuVoltageOffset] has a boot value record of 0, but booted with -70; control";
        var record = CpuXtuEvidence.Parse(new StringReader(log), second, second.AddSeconds(1));
        Assert.AreEqual(second.AddTicks(ticks), record.LogTime);
        Assert.AreEqual(-70d, record.CoreMv);
        Assert.IsNull(record.CacheMv);
    }

    [TestMethod]
    public void XtuRestrictionMustFallBetweenBootAndNowInclusive()
    {
        const string log = "2026/12/28-12:21:22.301|!ERR] Platform compatibility check failure - Virtualization-based security";
        var stamp = new DateTime(2026, 12, 28, 12, 21, 22, 301);
        Assert.IsTrue(CpuXtuEvidence.Parse(new StringReader(log), stamp, stamp).RestrictedThisBoot);
        Assert.IsNull(CpuXtuEvidence.Parse(new StringReader(log), stamp.AddTicks(1), stamp.AddHours(1)).RestrictedThisBoot);
        Assert.IsNull(CpuXtuEvidence.Parse(new StringReader(log), stamp.AddMinutes(-1), stamp.AddTicks(-1)).RestrictedThisBoot);
    }

    [TestMethod]
    [DataRow("2026/12/28-12:21:22.|")]
    [DataRow("2026/12/28-12:21:22.3012")]
    [DataRow("2026/12/28-12:21:22.3012x|")]
    [DataRow("2026/12/28-12:21:22.12345678|")]
    [DataRow("2026/12/28-12:21:22.3012Z|")]
    [DataRow("2026/12/28-12:21:22.3012 |")]
    [DataRow("2026/12/32-12:21:22.301|")]
    public void XtuRejectsMalformedOrUnterminatedTimestampFields(string prefix)
    {
        string log = $"{prefix}!ERR] Platform compatibility check failure - Virtualization-based security\n" +
            $"{prefix}WARN] -> Control [0x0000004F|Ring Voltage Offset] has a boot value record of 0, but booted with -70; control";
        var boot = new DateTime(2026, 12, 28);
        Assert.AreEqual(new CpuXtuEvidence(), CpuXtuEvidence.Parse(new StringReader(log), boot, boot.AddDays(1)));
    }

    private static byte[] MakeSensors()
    {
        var data = new byte[308 + 2 * 316];
        void Set(int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), value);
        "HWiS"u8.CopyTo(data);
        Set(4, 2); Set(12, 100); Set(20, 44); Set(24, 264); Set(28, 1);
        Set(32, 308); Set(36, 316); Set(40, 2);
        "CPU [#0]: Intel Core"u8.CopyTo(data.AsSpan(52));
        Set(308, 2); Set(624, 2);
        "IA Voltage Offset"u8.CopyTo(data.AsSpan(320));
        "CLR (CBo/LLC/Ring) Voltage Offset"u8.CopyTo(data.AsSpan(636));
        "V"u8.CopyTo(data.AsSpan(576));
        "mV"u8.CopyTo(data.AsSpan(892));
        BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(592), -0.070);
        BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(908), 0);
        return data;
    }

    [TestMethod]
    public void SensorOffsetsRequireCurrentOriginalCpuLabelsAndKnownUnits()
    {
        var data = MakeSensors();
        Assert.AreEqual(new CpuVoltageTelemetry(-70, 0), CpuVoltageTelemetry.Parse(data, 101));
        Assert.AreEqual(new CpuVoltageTelemetry(), CpuVoltageTelemetry.Parse(data, 111));
        data[576] = (byte)'A';
        Assert.IsNull(CpuVoltageTelemetry.Parse(data, 101).CoreMv);
        data[576] = (byte)'V';
        data[320] = (byte)'X';
        Assert.IsNull(CpuVoltageTelemetry.Parse(data, 101).CoreMv);
        data[52] = (byte)'G';
        Assert.IsNull(CpuVoltageTelemetry.Parse(data, 101).CacheMv);
    }

    [TestMethod]
    public void BadBoundsDeadSourceAndDuplicateReadingsNeverProduceOffsets()
    {
        var data = MakeSensors();
        for (int i = 0; i < data.Length; i++)
            Assert.AreEqual(new CpuVoltageTelemetry(), CpuVoltageTelemetry.Parse(data.AsSpan(0, i), 101));
        data.AsSpan(320, 128).CopyTo(data.AsSpan(636));
        Assert.IsNull(CpuVoltageTelemetry.Parse(data, 101).CoreMv);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(36), int.MaxValue);
        Assert.IsNull(CpuVoltageTelemetry.Parse(data, 101).CoreMv);
        data = MakeSensors();
        "DEAD"u8.CopyTo(data);
        Assert.AreEqual(new CpuVoltageTelemetry(), CpuVoltageTelemetry.Parse(data, 101));
    }
}
