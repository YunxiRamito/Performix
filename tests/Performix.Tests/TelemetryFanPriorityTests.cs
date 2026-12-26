using System.Diagnostics;
using PreySense.Core.Services;

namespace PreySense.Tests;

[TestClass]
[DoNotParallelize]
public sealed class TelemetryFanPriorityTests
{
    [TestInitialize]
    public void Initialize() => TelemetryCoordinator.Reset();

    [TestCleanup]
    public void Cleanup() => TelemetryCoordinator.Reset();

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ResumeDiscardsReadsAlreadyInProgress(bool onDemand)
    {
        int reads = 0, deliveries = 0;
        TelemetryCoordinator.ConfigureMetricSampler((_, _) =>
        {
            // Reproduce resume while the prior sensor call is outstanding, without timing races.
            if (++reads == 1) TelemetryCoordinator.InvalidateCurrentSnapshot();
            return TelemetrySnapshot.Empty with
            {
                IsValid = true, CpuTemp = 50 + reads, CpuRpm = 4000 + reads, TimestampTicks = 1
            };
        }, () => 1);
        TelemetryCoordinator.SnapshotAvailable += _ => deliveries++;
        TelemetryCoordinator.SetDemand(TelemetryDemand.FanController, true);

        if (onDemand)
            Assert.IsFalse(TelemetryCoordinator.SampleOnDemand(TelemetryMetrics.Hardware).IsValid);
        else
            TelemetryCoordinator.Poll();
        Assert.IsFalse(TelemetryCoordinator.CurrentSnapshot.IsValid);
        Assert.AreEqual(0, deliveries);

        if (onDemand)
            Assert.AreEqual(4002, TelemetryCoordinator.SampleOnDemand(TelemetryMetrics.Hardware).CpuRpm);
        else
        {
            TelemetryCoordinator.Poll();
            Assert.AreEqual(52, TelemetryCoordinator.CurrentSnapshot.CpuTemp);
            Assert.AreEqual(1, deliveries);
        }
        Assert.AreEqual(2, reads);
    }

    [TestMethod]
    public void SlowExternalReadYieldsToFanPollAndDoesNotReplayStaleRpm()
    {
        long now = 1;
        int fullReads = 0, fanReads = 0;
        var delivered = new List<TelemetrySnapshot>();
        TelemetryCoordinator.ConfigureMetricSampler((metrics, fanOnly) =>
        {
            if (fanOnly)
            {
                fanReads++;
                return TelemetrySnapshot.Empty with
                {
                    IsFanOnly = true, IsValid = true, ThermalTimestampTicks = now, CpuTemp = 92
                };
            }
            fullReads++;
            now += 2 * Stopwatch.Frequency;
            return TelemetrySnapshot.Empty with
            {
                IsValid = true, TimestampTicks = now, CpuTemp = 64, CpuRpm = 4000 + fullReads
            };
        }, () => now);
        TelemetryCoordinator.SnapshotAvailable += delivered.Add;
        TelemetryCoordinator.SetDemand(TelemetryDemand.FanController, true);

        var first = TelemetryCoordinator.SampleOnDemand(TelemetryMetrics.Hardware);
        now += Stopwatch.Frequency;
        for (int i = 0; i < 10; i++)
            Assert.AreEqual(first, TelemetryCoordinator.SampleOnDemand(TelemetryMetrics.Hardware));
        now += Stopwatch.Frequency;
        Assert.IsNull(TelemetryCoordinator.SampleOnDemand(TelemetryMetrics.Hardware).CpuRpm);
        Assert.AreEqual(1, fullReads);
        Assert.IsEmpty(delivered);

        TelemetryCoordinator.Poll();
        Assert.AreEqual(1, fanReads);
        Assert.AreEqual(92, delivered.Single().CpuTemp);
        Assert.AreEqual(4002, TelemetryCoordinator.SampleOnDemand(TelemetryMetrics.Hardware).CpuRpm);
        Assert.AreEqual(92, TelemetryCoordinator.CurrentSnapshot.CpuTemp);
        Assert.HasCount(1, delivered);
    }

    [TestMethod]
    public void FailedReadStillReservesNextTurnUntilFanDemandEnds()
    {
        int reads = 0;
        TelemetryCoordinator.ConfigureMetricSampler((_, _) =>
        {
            if (++reads == 1) throw new IOException("Simulated failed sensor");
            return TelemetrySnapshot.Empty with { IsValid = true, CpuRpm = 4250 };
        });
        TelemetryCoordinator.SetDemand(TelemetryDemand.FanController, true);
        Assert.IsFalse(TelemetryCoordinator.SampleOnDemand(TelemetryMetrics.Hardware).IsValid);
        Assert.IsFalse(TelemetryCoordinator.SampleOnDemand(TelemetryMetrics.Hardware).IsValid);
        Assert.AreEqual(1, reads);
        TelemetryCoordinator.SetDemand(TelemetryDemand.FanController, false);
        Assert.AreEqual(4250, TelemetryCoordinator.SampleOnDemand(TelemetryMetrics.Hardware).CpuRpm);
        Assert.AreEqual(2, reads);
    }
}
