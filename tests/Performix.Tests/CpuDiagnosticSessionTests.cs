using PreySense.Core.Diagnostics;

namespace PreySense.Tests;

[TestClass]
public class CpuDiagnosticSessionTests
{
    [TestMethod]
    public void EdpGroupsExcludeMissingCountersAndKeepIndependentDenominators()
    {
        static CpuDiagnosticSample Sample(double? busy, bool? edp, bool? current) =>
            new(default, new() { BusyPercent = busy }, new() { Edp = edp, CurrentLimit = current }, new(), false);

        var summary = CpuDiagnosticSession.SummarizeEdp([
            Sample(null, true, true), Sample(double.NaN, true, true), Sample(101, true, true),
            Sample(-1, true, true), Sample(95, null, true), Sample(33, null, false),
            Sample(0, false, true), Sample(89.99, true, true),
            Sample(90, true, false), Sample(91, true, null), Sample(99, false, true), Sample(100, true, true)
        ]);
        Assert.AreEqual((1, 2), summary.Lower);
        Assert.AreEqual((3, 4), summary.High);
        Assert.AreEqual((1, 2), summary.CurrentDuringHighEdp);
        Assert.AreEqual((0, 0), CpuDiagnosticSession.SummarizeEdp([Sample(90, true, null)]).CurrentDuringHighEdp);
    }

    [TestMethod]
    public async Task PersistentImplausiblePowerIsFlaggedAndUnknownEdpIsExcluded()
    {
        var os = new CpuOsReading { BusyPercent = 90, FrequencyMhz = 3900 };
        var msr = new CpuMsrReading { Status = "ok", PackageWatts = 5.6, Edp = true };
        using var session = new CpuDiagnosticSession(() => os, () => msr, () => new(), () => { });
        Assert.IsFalse((await session.SampleAsync()).PowerSuspect);
        msr = msr with { Edp = null };
        Assert.IsFalse((await session.SampleAsync()).PowerSuspect);
        msr = msr with { Edp = false };
        Assert.IsTrue((await session.SampleAsync()).PowerSuspect);
        os = os with { BusyPercent = 89 };
        Assert.IsFalse((await session.SampleAsync()).PowerSuspect);
        Assert.AreEqual((1, 2), CpuDiagnosticSession.HighLoadEdp(session.History));
    }

    [TestMethod]
    public async Task SourceFailuresRemainUnknownAndHistoryIsBounded()
    {
        int probes = 0, sequence = 0;
        using var session = new CpuDiagnosticSession(
            () => new() { FrequencyMhz = ++sequence }, () => throw new IOException(),
            () => { probes++; throw new UnauthorizedAccessException(); }, () => { });
        for (int i = 0; i < 122; ++i) await session.SampleAsync();
        Assert.AreEqual(1, probes);
        var history = session.History;
        Assert.HasCount(120, history);
        Assert.AreEqual(3d, history[0].Os.FrequencyMhz);
        Assert.IsNull(history[0].Msr.Edp);
        Assert.AreEqual((0, 0), CpuDiagnosticSession.HighLoadEdp(history));
    }

    [TestMethod]
    public async Task DisposalDuringBlockedReadIsNonBlockingAndClosesOnlyOnce()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim(false);
        using var cancellation = new CancellationTokenSource();
        int closed = 0;
        using var session = new CpuDiagnosticSession(
            () => { entered.SetResult(); release.Wait(TimeSpan.FromSeconds(10)); return new(); },
            () => new(), () => new(), () => closed++);
        var task = session.SampleAsync(cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.SampleAsync());
            cancellation.Cancel();
            session.Dispose();
            Assert.AreEqual(0, closed);
        }
        finally { release.Set(); }
        await Assert.ThrowsAsync<OperationCanceledException>(() => task);
        session.Dispose();
        Assert.AreEqual(1, closed);
        Assert.IsEmpty(session.History);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => session.SampleAsync());
    }

    [TestMethod]
    public async Task ResumeKeepsSamplesWithoutKeepingTheDeviceOpen()
    {
        int closed = 0;
        using var first = new CpuDiagnosticSession(() => new(), () => new(), () => new(), () => closed++);
        var sample = await first.SampleAsync();
        Assert.Throws<InvalidOperationException>(() => { _ = first.Resume(); });
        first.Dispose();
        using var next = first.Resume();
        Assert.AreEqual(1, closed);
        Assert.AreSame(sample, next.History.Single());
    }

    [TestMethod]
    public async Task ExportIsInvariantAndOnlyReplacesTheChosenCsv()
    {
        using var session = new CpuDiagnosticSession(
            () => new() { BusyPercent = 92.25, LogicalMhz = [3700, null, 3800] },
            () => new(), () => new(), () => { });
        await session.SampleAsync();
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "out.csv");
            await File.WriteAllTextAsync(path, "original");
            using var stopped = new CancellationTokenSource();
            stopped.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => session.ExportAsync(path, stopped.Token));
            Assert.AreEqual("original", await File.ReadAllTextAsync(path));
            Assert.Throws<ArgumentException>(() => { _ = session.ExportAsync(path + ".exe"); });
            await session.ExportAsync(path);
            var rows = await File.ReadAllLinesAsync(path);
            Assert.HasCount(2, rows);
            StringAssert.Contains(rows[0], "IA_EDP_Log");
            StringAssert.Contains(rows[0], "Ring_EDP_Log");
            var fields = rows[1].Split(',');
            Assert.HasCount(rows[0].Split(',').Length, fields);
            Assert.AreEqual("92.25", fields[1]);
            Assert.AreEqual("", fields[7]);
            Assert.AreEqual("3700||3800", fields[22]);
            Assert.HasCount(1, directory.GetFiles());
        }
        finally { directory.Delete(true); }
    }
}
