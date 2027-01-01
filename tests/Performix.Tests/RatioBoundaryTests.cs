using System.Text.Json;
using PreySense.Core.Diagnostics;
using PreySense.Core.Hardware;

namespace PreySense.Tests;

[TestClass]
public sealed class RatioBoundaryTests
{
    private const ulong Low = 0x2A2A2A2A2A2A2A2AUL;
    private const ulong Performance = 0x2C2C2C2C2C2C2C2CUL;
    private const ulong Turbo = 0x2E2E2E2E2E2E2E2EUL;
    private const ulong Stock = 0x2C2D2E2F30303131UL;

    [TestMethod]
    public void OnlyDistinct42_44_46TablesCanTransitionInEitherDirection()
    {
        ulong[] known = [Low, Performance, Turbo];
        foreach (ulong from in known)
        foreach (ulong to in known)
            Assert.AreEqual(from != to, RatioRecord.Allowed(from, to));

        for (ulong ratio = 0; ratio <= 255; ratio++)
        {
            if (ratio is 42 or 44 or 46) continue;
            ulong unsupported = ratio * 0x0101010101010101UL;
            foreach (ulong valid in known)
            {
                Assert.IsFalse(RatioRecord.Allowed(valid, unsupported));
                Assert.IsFalse(RatioRecord.Allowed(unsupported, valid));
            }
        }
    }

    [TestMethod]
    public void MixedOrPartiallyChangedTablesAreNeverWriteEndpoints()
    {
        foreach (ulong valid in new[] { Low, Performance, Turbo })
        {
            Assert.IsFalse(RatioRecord.Allowed(Stock, valid));
            Assert.IsFalse(RatioRecord.Allowed(valid, Stock));
            for (int i = 0; i < 8; i++)
            {
                // Every entry is a supported ratio, but one differs from its neighbors.
                ulong mixed = Low + (2UL << (i * 8));
                Assert.IsFalse(RatioRecord.Allowed(valid, mixed));
                Assert.IsFalse(RatioRecord.Allowed(mixed, valid));
            }
        }
    }

    [TestMethod]
    public void RawTablePacksOneCoreAtTheLowEndAndEightCoresAtTheHighEnd()
    {
        var stock = new CpuMsrReading { TurboRatios = [49, 49, 48, 48, 47, 46, 45, 44] };
        Assert.AreEqual<ulong?>(Stock, stock.RawTurboTable());
        var distinct = new CpuMsrReading { TurboRatios = [1, 2, 3, 4, 5, 6, 7, 254] };
        Assert.AreEqual<ulong?>(0xFE07060504030201UL, distinct.RawTurboTable());
    }

    [TestMethod]
    public void RawTableRejectsMissingExtraOrInvalidEntriesInsteadOfTruncating()
    {
        foreach (int count in new[] { 0, 7, 9 })
            Assert.IsNull(new CpuMsrReading { TurboRatios = Enumerable.Repeat(44, count).ToArray() }.RawTurboTable());
        foreach (int value in new[] { int.MinValue, -1, 0, 255, 256, int.MaxValue })
        for (int i = 0; i < 8; i++)
        {
            var ratios = Enumerable.Repeat(44, 8).ToArray();
            ratios[i] = value;
            Assert.IsNull(new CpuMsrReading { TurboRatios = ratios }.RawTurboTable());
        }
    }

    [TestMethod]
    public void JournalReplacesItsOwnPendingRecordAndClearsOnlyAfterRelease()
    {
        var dir = Directory.CreateTempSubdirectory("Performix-Ratios-");
        try
        {
            var journal = new TurboRatioJournal(dir.FullName);
            Assert.IsFalse(journal.Exists);
            journal.Save(new RatioRecord(Low, Performance, Turbo));
            Assert.IsTrue(journal.Exists);
            var file = dir.GetFiles().Single();
            Assert.AreEqual("ratio-recovery.json", file.Name);
            using var pending = JsonDocument.Parse(File.ReadAllBytes(file.FullName));
            Assert.AreEqual("MSR_TURBO_RATIO_LIMIT", pending.RootElement.GetProperty("table").GetString());
            Assert.AreEqual("42/42/42/42/42/42/42/42", pending.RootElement.GetProperty("original").GetString());
            Assert.AreEqual("44/44/44/44/44/44/44/44", pending.RootElement.GetProperty("last").GetString());
            Assert.AreEqual("46/46/46/46/46/46/46/46", pending.RootElement.GetProperty("requested").GetString());

            journal.Save(new RatioRecord(Low, Turbo));
            using var confirmed = JsonDocument.Parse(File.ReadAllBytes(file.FullName));
            Assert.AreEqual("42/42/42/42/42/42/42/42", confirmed.RootElement.GetProperty("original").GetString());
            Assert.AreEqual("46/46/46/46/46/46/46/46", confirmed.RootElement.GetProperty("last").GetString());
            Assert.AreEqual(JsonValueKind.Null, confirmed.RootElement.GetProperty("requested").ValueKind);
            Assert.HasCount(1, dir.GetFiles());
            journal.Save(null);
            Assert.IsFalse(journal.Exists);
            Assert.IsEmpty(dir.GetFiles());
        }
        finally { dir.Delete(recursive: true); }
    }

    [TestMethod]
    public void PreviousJournalSurvivesFailedSaveAndOnlyTheFailedWritersTempIsRemoved()
    {
        var dir = Directory.CreateTempSubdirectory("Performix-Ratios-");
        try
        {
            var previous = new TurboRatioJournal(dir.FullName);
            previous.Record(true);
            var file = dir.GetFiles().Single();
            byte[] original = File.ReadAllBytes(file.FullName);
            var unrelated = Path.Combine(dir.FullName, file.Name + ".unrelated.tmp");
            File.WriteAllText(unrelated, "preserve");

            var next = new TurboRatioJournal(dir.FullName);
            Assert.IsTrue(next.Exists);
            Assert.Throws<IOException>(() => next.Save(new RatioRecord(Low, Low, Performance)));
            next.Save(null);
            Assert.IsTrue(next.Exists);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(file.FullName));
            Assert.HasCount(2, dir.GetFiles());
            Assert.AreEqual("preserve", File.ReadAllText(unrelated));

            previous.Record(false);
            Assert.AreEqual(unrelated, dir.GetFiles().Single().FullName);
        }
        finally { dir.Delete(recursive: true); }
    }
}
