using System.Text.Json;
using PreySense.Core.Hardware;

namespace PreySense.Tests;

[TestClass]
public sealed class CpuBridgeProtocolTests
{
    private const string Original = "v1,65,90,0,0,0,49,49,48,47,46,45,44,43";
    private const string Applied = "v1,115,115,-70,-70,-35,46,46,46,46,46,46,46,46";
    private const string Prepared = $"READY {Original}|{Applied}\n";

    [TestMethod]
    public async Task ConfirmOnlyAfterSnapshotRecorded()
    {
        using var input = new StringWriter();
        using var output = new StringReader(Prepared + "OK " + Applied);
        bool recorded = false;
        var verified = await CpuBridgeProtocol.ExchangeAsync(output, input, (before, target) =>
        {
            Assert.AreEqual(Original, before);
            Assert.AreEqual(Applied, target);
            Assert.AreEqual("", input.ToString());
            recorded = true;
            return Task.CompletedTask;
        }, default);
        Assert.IsTrue(recorded);
        Assert.AreEqual(Applied, verified);
        Assert.AreEqual("COMMIT" + Environment.NewLine, input.ToString());
    }

    [TestMethod]
    [DataRow("READY bad|bad")]
    [DataRow("READY " + Original + "|v1,15")]
    [DataRow("OK " + Applied)]
    [DataRow("READY " + Original + "|" + Applied + "|extra")]
    [DataRow("READY " + Original + "|v1,115,115,--,0,0,46,46,46,46,46,46,46,46")]
    public async Task NeverAcknowledgeInvalidOrUnpreparedChanges(string line)
    {
        using var input = new StringWriter();
        using var output = new StringReader(line);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CpuBridgeProtocol.ExchangeAsync(
            output, input, (_, _) => throw new AssertFailedException(), default));
        Assert.AreEqual("", input.ToString());
    }

    [TestMethod]
    public async Task ReadOnlyNeverAcknowledgesAWriteAndAllowsMissingValues()
    {
        using var input = new StringWriter();
        using var bad = new StringReader(Prepared);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CpuBridgeProtocol.ExchangeAsync(bad, input, null, default));
        string missing = Applied.Replace("-35", "--") + "|GPU";
        using var diagnostic = new StringReader("OK " + missing);
        Assert.AreEqual(missing, await CpuBridgeProtocol.ExchangeAsync(diagnostic, input, null, default));
        Assert.AreEqual("", input.ToString());
    }

    [TestMethod]
    public async Task LostPowerOrTimeoutBeforeCommitDoesNotSendApproval()
    {
        using var input = new StringWriter();
        using var first = new StringReader(Prepared);
        await Assert.ThrowsExactlyAsync<IOException>(() => CpuBridgeProtocol.ExchangeAsync(
            first, input, (_, _) => throw new IOException("power changed"), default));
        using var second = new StringReader(Prepared);
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => CpuBridgeProtocol.ExchangeAsync(
            second, input, (_, _) => { cts.Cancel(); return Task.CompletedTask; }, cts.Token));
        Assert.AreEqual("", input.ToString());
    }

    [TestMethod]
    public void CanonicalComparisonsIgnoreSdkTrailingZeros()
    {
        Assert.AreEqual(Applied, CpuBridgeProtocol.Canonical(Applied.Replace("-70", "-70.000")));
        Assert.ThrowsExactly<InvalidDataException>(() => CpuBridgeProtocol.Canonical(Applied.Replace("-70", "NaN")));
    }

    [TestMethod]
    public void JournalIsEvidenceOnlyAndCleansUpJustItsOwnSession()
    {
        var dir = Directory.CreateTempSubdirectory("Performix-Xtu-");
        try
        {
            var first = new CpuRecoveryJournal(dir.FullName);
            var record = new CpuRecovery(Original, Original, Applied);
            first.Save(record);
            var file = dir.GetFiles("*.json").Single();
            using var data = JsonDocument.Parse(File.ReadAllText(file.FullName));
            Assert.AreEqual(Applied, data.RootElement.GetProperty("Pending").GetString());
            Assert.IsFalse(first.HasPrevious);
            var next = new CpuRecoveryJournal(dir.FullName);
            Assert.IsTrue(next.HasPrevious);
            next.Save(record);
            next.Save(null);
            Assert.IsTrue(File.Exists(file.FullName));
            Assert.HasCount(1, dir.GetFiles());
            first.Save(null);
            Assert.IsEmpty(dir.GetFiles());
        }
        finally { dir.Delete(recursive: true); }
    }
}
