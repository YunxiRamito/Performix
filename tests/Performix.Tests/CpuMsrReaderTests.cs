using System.Diagnostics;
using PreySense.Core.Diagnostics;

namespace PreySense.Tests;

[TestClass]
public sealed class CpuMsrReaderTests
{
    private const string Identifier = "Intel64 Family 6 Model 141 Stepping 1";
    private const string Name = "11th Gen Intel(R) Core(TM) i9-11900H @ 2.50GHz";
    private const ulong Units = 0xA0E03;

    [TestMethod]
    public void CpuGate_RequiresValidatedVendorFamilyModelAndExactSku()
    {
        Assert.IsTrue(CpuMsrReader.IsSupportedCpu("GenuineIntel", Identifier, Name));
        Assert.IsFalse(CpuMsrReader.IsSupportedCpu("AuthenticAMD", Identifier, Name));
        Assert.IsFalse(CpuMsrReader.IsSupportedCpu("GenuineIntel", Identifier.Replace("141", "140"), Name));
        Assert.IsFalse(CpuMsrReader.IsSupportedCpu("GenuineIntel", Identifier, Name.Replace("11900H", "11900HK")));
        Assert.IsFalse(CpuMsrReader.IsSupportedCpu(null, null, null));
    }

    [TestMethod]
    public void SignedModule_IsEmbeddedAndDigestRejectsModifiedBytes()
    {
        var module = CpuMsrReader.ReadModule();
        Assert.IsTrue(CpuMsrReader.IsTrustedModule(module));
        module[^1] ^= 1;
        Assert.IsFalse(CpuMsrReader.IsTrustedModule(module));
        Assert.IsFalse(CpuMsrReader.IsTrustedModule([]));
    }

    [TestMethod]
    public void Captured11900H_ReadsRatiosAndEnabledLimitsAndIgnoresLogBits()
    {
        var reading = new CpuMsrDecoder().Decode(0x2C2D2E2F30303131, 0x618,
            0x0042839800DF82D0, Units, 0x11000100, 0x11000100, 123, 0);
        Assert.AreEqual("ok", reading.Status);
        CollectionAssert.AreEqual(new[] { 49, 49, 48, 48, 47, 46, 45, 44 }, reading.TurboRatios);
        Assert.AreEqual("0x0000000000000618", reading.VrRaw);
        Assert.AreEqual(90d, reading.Pl1Watts);
        Assert.AreEqual(115d, reading.Pl2Watts);
        Assert.IsNull(reading.PackageWatts);
        Assert.IsTrue(reading.Edp);
        Assert.IsTrue(reading.EdpLog);
        Assert.IsTrue(reading.RingEdp);
        Assert.IsTrue(reading.RingEdpLog);
        Assert.IsFalse(reading.MaxTurbo);
        Assert.IsFalse(reading.Pl1);
        Assert.IsFalse(reading.Pl2);
        Assert.IsFalse(reading.Thermal);
        Assert.IsFalse(reading.Prochot);
    }

    [TestMethod]
    public void ThrottleStopProfile_CompareAllEightLimitsToXtu()
    {
        var msr = new CpuMsrDecoder().Decode(0x2E2E2E2E2E2E2E2E, null, null, null, null, null, null, 0);
        var xtu = Enumerable.Repeat("46", 8).ToArray();
        Assert.IsTrue(msr.MatchesXtuRatios(xtu) is true);
        xtu[7] = "44";
        Assert.IsTrue(msr.MatchesXtuRatios(xtu) is false);
        xtu[0] = "--";
        Assert.IsNull(msr.MatchesXtuRatios(xtu));
        Assert.IsNull(msr.MatchesXtuRatios(xtu[1..]));
        Assert.IsNull(new CpuMsrReading().MatchesXtuRatios(Enumerable.Repeat("46", 8).ToArray()));
    }

    [TestMethod]
    public void MissingData_DoesNotBecomeZeroOrFalse()
    {
        var decoder = new CpuMsrDecoder();
        var missing = decoder.Decode(0, null, null, null, null, null, null, 0);
        Assert.AreEqual("unavailable", missing.Status);
        Assert.IsEmpty(missing.TurboRatios);
        Assert.IsNull(missing.VrRaw);
        Assert.IsNull(missing.Pl1Watts);
        Assert.IsNull(missing.Pl2Watts);
        Assert.IsNull(missing.Edp);
        Assert.IsNull(missing.EdpLog);
        Assert.IsNull(missing.RingEdp);
        Assert.IsNull(missing.RingEdpLog);
        Assert.IsNull(missing.Prochot);
        var partial = decoder.Decode(null, 0, 0x0000800800000008, Units, 0, null, null, 0);
        Assert.AreEqual("partial", partial.Status);
        Assert.AreEqual("0x0000000000000000", partial.VrRaw);
        Assert.IsFalse(partial.Edp);
        Assert.IsNull(partial.RingEdp);
        Assert.IsNull(partial.Pl1Watts);
        Assert.AreEqual(1d, partial.Pl2Watts);
    }

    [TestMethod]
    public void SentinelAndLogs_DoNotTriggerActiveFlags()
    {
        var decoder = new CpuMsrDecoder();
        const ulong bad = ulong.MaxValue;
        var invalid = decoder.Decode(bad, bad, bad, bad, bad, bad, bad, 0);
        Assert.AreEqual("unavailable", invalid.Status);
        Assert.IsNull(invalid.Edp);
        var active = decoder.Decode(null, null, null, null, 0x01001C03, 0x01000000, null, 0);
        Assert.IsTrue(active.MaxTurbo);
        Assert.IsTrue(active.Pl1);
        Assert.IsTrue(active.Pl2);
        Assert.IsTrue(active.Thermal);
        Assert.IsTrue(active.Prochot);
        Assert.IsFalse(active.Edp);
        Assert.IsFalse(active.RingEdp);
    }

    [TestMethod]
    public void CoreLimits_RequireThermalMonitorDtsAndHwp()
    {
        const int thermalMonitor = 1 << 22;
        Assert.IsTrue(CpuMsrReader.SupportsCoreLimits(thermalMonitor, 0x81));
        Assert.IsFalse(CpuMsrReader.SupportsCoreLimits(0, 0x81));
        Assert.IsFalse(CpuMsrReader.SupportsCoreLimits(thermalMonitor, 0x80));
        Assert.IsFalse(CpuMsrReader.SupportsCoreLimits(thermalMonitor, 1));
    }

    [TestMethod]
    public void PackageFlags_SeparateIaAndRingAlertsFromLogsAndConfiguration()
    {
        var decoder = new CpuMsrDecoder();
        var sample = decoder.Decode(null, 0x80000618, null, null, 0x01000060, 0x01000080, null, 0);
        Assert.IsTrue(sample.Ratl);
        Assert.IsTrue(sample.VrThermal);
        Assert.IsFalse(sample.VrTdc);
        Assert.IsFalse(sample.RingVrThermal);
        Assert.IsTrue(sample.RingVrTdc);
        Assert.IsTrue(sample.VrConfigLocked);
        Assert.IsFalse(sample.Edp);
        Assert.IsTrue(sample.EdpLog);
        Assert.IsFalse(sample.RingEdp);
        Assert.IsTrue(sample.RingEdpLog);
        var inverse = decoder.Decode(null, 0x618, null, null, 0x00600080, 0x00800040, null, 0);
        Assert.IsFalse(inverse.Ratl);
        Assert.IsFalse(inverse.VrThermal);
        Assert.IsTrue(inverse.VrTdc);
        Assert.IsTrue(inverse.RingVrThermal);
        Assert.IsFalse(inverse.RingVrTdc);
        Assert.IsFalse(inverse.VrConfigLocked);
        Assert.IsNull(inverse.CurrentLimit);
        Assert.IsNull(inverse.SampledProcessor);
    }

    [TestMethod]
    public void CoreFlags_IgnoreStickyLogsAndDropAttributionOnMigration()
    {
        var decoder = new CpuMsrDecoder();
        var stable = decoder.Decode(null, null, null, null, null, null, null, 0, 0x80009000, 3, 3, true);
        Assert.IsTrue(stable.CurrentLimit);
        Assert.IsFalse(stable.CrossDomain);
        Assert.AreEqual(3, stable.SampledProcessor);
        Assert.IsNull(stable.VrConfigLocked);
        Assert.IsNull(stable.VrThermal);
        var migrated = decoder.Decode(null, null, null, null, null, null, null, 0, 0x80006000, 3, 5, true);
        Assert.IsFalse(migrated.CurrentLimit);
        Assert.IsTrue(migrated.CrossDomain);
        Assert.IsNull(migrated.SampledProcessor);
    }

    [TestMethod]
    public void InvalidCoreSample_DoesNotInvalidatePackageDataOrReportFalse()
    {
        foreach (ulong? raw in new ulong?[] { null, 0, 0x5000, uint.MaxValue, ulong.MaxValue })
        {
            var sample = new CpuMsrDecoder().Decode(0x2C2D2E2F30303131, 0x618,
                0x0042839800DF82D0, Units, 0x100, 0x100, 123, 0, raw, 2, 2, true);
            Assert.AreEqual("partial", sample.Status);
            Assert.IsTrue(sample.Edp);
            Assert.IsNull(sample.CurrentLimit);
            Assert.IsNull(sample.CrossDomain);
            Assert.IsNull(sample.SampledProcessor);
        }
    }

    [TestMethod]
    public void PackagePower_UsesEnergyScaleElapsedTimeAndUnsignedWrap()
    {
        var decoder = new CpuMsrDecoder();
        Assert.IsNull(Power(decoder, 0xFFFFC000, 0));
        Assert.AreEqual(0.5d, Power(decoder, 0, 2));
        Assert.AreEqual(90d, Power(decoder, 90 * 16384, 3));
        Assert.IsNull(Power(decoder, 90 * 16384, 4));
        Assert.IsNull(Power(decoder, 0, 5));
        Assert.IsNull(Power(decoder, 1_000 * 16384, 6));
    }

    [TestMethod]
    public void PackagePower_DropsInterruptedOrMismatchedIntervals()
    {
        var decoder = new CpuMsrDecoder();
        Assert.IsNull(Power(decoder, 0, 0));
        Assert.IsNull(Power(decoder, 16384, 0));
        Assert.IsNull(Power(decoder, 32768, 31));
        Assert.IsNull(Power(decoder, null, 32));
        Assert.IsNull(Power(decoder, 65536, 33));
        Assert.IsNull(Power(decoder, 81920, 34, 0xA0F03));
        Assert.IsNull(Power(decoder, 98304, 35, null));
        Assert.IsNull(Power(decoder, 114688, 36));
        Assert.AreEqual(1d, Power(decoder, 131072, 37));
    }

    [TestMethod]
    public void Failures_UseStableStatusTokensWithoutHardwareAccess()
    {
        Assert.AreEqual("access_denied", CpuMsrReader.ErrorStatus(unchecked((int)0x80070005)));
        Assert.AreEqual("no_driver", CpuMsrReader.ErrorStatus(unchecked((int)0x80070002)));
        Assert.AreEqual("unavailable", CpuMsrReader.ErrorStatus(-1));
        using var reader = new CpuMsrReader();
        reader.Dispose();
        Assert.AreEqual("unavailable", reader.Read().Status);
    }

    private static double? Power(CpuMsrDecoder decoder, ulong? counter, int second, ulong? units = Units)
        => decoder.Decode(null, null, null, units, null, null, counter, second * Stopwatch.Frequency).PackageWatts;
}
