using System.Text.Json;
using PreySense.Core.Configuration;
using PreySense.Core.Hardware;

namespace PreySense.Tests;

[TestClass]
public class CpuTuningPresetTests
{
    [TestMethod]
    public void BridgeArgumentsPreserveSignedTicksAndDomainOrder()
    {
        CollectionAssert.AreEqual(new[] { 115, 115, 46, -72, -72, -36 }, new CpuTuningPreset().ToArguments());
        var limits = new CpuTuningPreset(15, 115, 25, -79.1015625, 0, -0.9765625);
        CollectionAssert.AreEqual(new[] { 15, 115, 25, -81, 0, -1 }, limits.ToArguments());
    }

    [TestMethod]
    public async Task RejectsOutOfRangeAndUnquantizedValuesBeforeCallingHardware()
    {
        var session = new CpuTuningSession((_, _, _) => throw new AssertFailedException(), _ => throw new AssertFailedException());
        CpuTuningPreset[] invalid =
        [
            new(Pl1Watts: 14), new(Pl2Watts: 116), new(90, 89), new(Ratio: 24), new(Ratio: 47),
            new(CoreMv: CpuTuningPreset.StepMv), new(CacheMv: -82 * CpuTuningPreset.StepMv),
            new(GpuMv: -35), new(CoreMv: double.NaN), new(CacheMv: double.NegativeInfinity)
        ];
        foreach (var preset in invalid)
        {
            Assert.IsFalse(preset.IsValid());
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => preset.ToArguments());
            await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => session.EnableAsync(4, preset));
        }
        foreach (byte mode in new byte[] { 0, 1, 6, 255 })
            await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => session.EnableAsync(mode, new()));
        Assert.IsFalse(session.HasWork);
    }

    [TestMethod]
    public async Task OldConfigAndSavedSettingsDoNotArmEitherModeOnStartup()
    {
        var tuning = JsonSerializer.Deserialize<TuningConfig>("{}")!;
        Assert.IsEmpty(tuning.IntelCpuPresets);
        tuning.IntelCpuPresets[CpuTuningPreset.Key(4)] = new(90, 105, 44);
        tuning.IntelCpuPresets[CpuTuningPreset.Key(5)] = new();
        var saved = JsonSerializer.Deserialize<TuningConfig>(JsonSerializer.Serialize(tuning))!;
        Assert.AreEqual(new CpuTuningPreset(90, 105, 44), saved.IntelCpuPresets["Performance"]);
        Assert.AreEqual(new CpuTuningPreset(), saved.IntelCpuPresets["Turbo"]);
        var session = new CpuTuningSession((_, _, _) => throw new AssertFailedException(), _ => throw new AssertFailedException());
        await session.ReconcileAsync(4);
        await session.ReconcileAsync(5);
        Assert.IsFalse(session.HasWork);
    }

    [TestMethod]
    public void RatioComparisonChecksAllEightLimitsAndDistinguishesMissingReadings()
    {
        var target = new CpuTuningPreset(Ratio: 44);
        string[] ratios = Enumerable.Repeat("46", 8).ToArray();
        Assert.IsTrue(target.MatchesRatios(ratios) is false);
        Array.Fill(ratios, "44");
        Assert.IsTrue(target.MatchesRatios(ratios) is true);
        ratios[7] = "43";
        Assert.IsTrue(target.MatchesRatios(ratios) is false);
        ratios[7] = "--";
        Assert.IsNull(target.MatchesRatios(ratios));
        Assert.IsNull(target.MatchesRatios(ratios[..7]));
    }

    [TestMethod]
    public async Task SaveOnlyRetiresPreviousPresetWithoutWritingAndPreservesRestore()
    {
        var writes = new List<int>();
        var restores = new List<CpuRecovery>();
        var session = new CpuTuningSession((_, p, prepare) =>
        {
            writes.Add(p.Ratio);
            prepare("original", "applied");
            return Task.FromResult("applied");
        }, recovery => { restores.Add(recovery); return Task.FromResult(""); });

        var applied = new CpuTuningPreset(Ratio: 46);
        var edited = applied with { Ratio = 44 };
        await session.EnableAsync(4, applied);
        Assert.IsTrue(session.IsApplied(4, applied));
        Assert.IsFalse(session.IsApplied(4, edited));
        Assert.IsFalse(session.IsApplied(4, applied with { Pl1Watts = 95 }));
        session.PresetSaved(4, edited);
        Assert.IsFalse(session.Armed(4));
        Assert.IsFalse(session.IsApplied(4, applied));
        Assert.IsFalse(session.IsApplied(4, edited));
        Assert.IsTrue(session.CanStop(4));
        await session.ReconcileAsync(4);
        Assert.IsEmpty(restores);
        await session.ReconcileAsync(1);
        await session.ReconcileAsync(4);
        Assert.AreEqual(new CpuRecovery("original", "applied"), restores.Single());
        CollectionAssert.AreEqual(new[] { 46 }, writes);
        Assert.IsFalse(session.HasWork);
        Assert.IsFalse(session.CanStop(4));
    }

    [TestMethod]
    public async Task FailedReplacementCannotRearmOldValuesAndCanStillBeStopped()
    {
        CpuRecovery? restored = null;
        var session = new CpuTuningSession((_, p, prepare) =>
        {
            if (p.Ratio == 44) throw new InvalidOperationException("Locked.");
            prepare("original", "applied");
            return Task.FromResult("applied");
        }, recovery => { restored = recovery; return Task.FromResult(""); });
        await session.EnableAsync(4, new());
        var edited = new CpuTuningPreset(Ratio: 44);
        session.PresetSaved(4, edited);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => session.EnableAsync(4, edited));
        Assert.IsFalse(session.Armed(4));
        Assert.IsTrue(session.CanStop(4));
        await session.DisableAsync(4);
        Assert.AreEqual(new CpuRecovery("original", "applied"), restored);
        Assert.IsFalse(session.HasWork);
    }

    [TestMethod]
    public async Task SavingUnchangedOrOtherModeDoesNotDisarmCurrentPreset()
    {
        var session = new CpuTuningSession((_, _, prepare) =>
        {
            prepare("original", "applied");
            return Task.FromResult("applied");
        }, _ => Task.FromResult(""));
        await session.EnableAsync(5, new());
        session.PresetSaved(4, new(Ratio: 44));
        session.PresetSaved(5, new());
        Assert.IsTrue(session.IsApplied(5, new()));
        Assert.IsFalse(session.CanStop(4));
        Assert.IsTrue(session.Armed(5));
    }

    [TestMethod]
    public async Task SwitchingArmedModesKeepsFirstSnapshotUntilAcDisconnectOrLowerMode()
    {
        var writes = new List<int>();
        var restores = new List<string>();
        string? live = null;
        var session = new CpuTuningSession((_, p, prepare) =>
        {
            writes.Add(p.Ratio);
            string target = $"ratio-{p.Ratio}";
            prepare(live ?? $"snapshot-{writes.Count}", target);
            return Task.FromResult(live = target);
        }, s => { restores.Add(s.Original); live = null; return Task.FromResult(""); });

        await session.EnableAsync(4, new(Ratio: 44));
        await session.EnableAsync(5, new(Ratio: 46));
        await session.ReconcileAsync(4);
        await session.ReconcileAsync(4);
        await session.ReconcileAsync(null);
        await session.ReconcileAsync(null);
        Assert.IsNull(session.Active);
        Assert.IsTrue(session.Armed(4));
        Assert.IsTrue(session.Armed(5));
        await session.ReconcileAsync(5);
        await session.DisableAsync(4);
        await session.ReconcileAsync(1);
        await session.ReconcileAsync(4);
        await session.DisableAsync(5);
        CollectionAssert.AreEqual(new[] { 44, 46, 44, 46 }, writes);
        CollectionAssert.AreEqual(new[] { "snapshot-1", "snapshot-4" }, restores);
        Assert.IsFalse(session.HasWork);
    }

    [TestMethod]
    public async Task FailedInitialWriteNeverArmsAndFailedReentryRestoresOriginalState()
    {
        bool fail = true;
        var restores = new List<string>();
        string live = "before-44";
        var session = new CpuTuningSession((_, p, prepare) =>
        {
            if (fail) throw new IOException();
            prepare(live, p.Ratio.ToString());
            return Task.FromResult(live = p.Ratio.ToString());
        }, s => { restores.Add(s.Original); return Task.FromResult(""); });
        await Assert.ThrowsExactlyAsync<IOException>(() => session.EnableAsync(4, new()));
        Assert.IsFalse(session.HasWork);
        fail = false;
        await session.EnableAsync(4, new(Ratio: 44));
        await session.EnableAsync(5, new());
        fail = true;
        await Assert.ThrowsExactlyAsync<IOException>(() => session.ReconcileAsync(4));
        Assert.IsFalse(session.Armed(4));
        Assert.IsTrue(session.Armed(5));
        Assert.IsNull(session.Active);
        CollectionAssert.AreEqual(new[] { "before-44" }, restores);
    }

    [TestMethod]
    public async Task FailedRestoreKeepsSnapshotForRetry()
    {
        var attempts = new List<string>();
        var session = new CpuTuningSession((_, _, prepare) =>
        {
            prepare("original", "applied");
            return Task.FromResult("applied");
        }, s =>
        {
            attempts.Add(s.Original);
            return attempts.Count == 1 ? Task.FromException<string>(new IOException()) : Task.FromResult("");
        });
        await session.EnableAsync(5, new());
        await Assert.ThrowsExactlyAsync<IOException>(() => session.DisableAsync(5));
        Assert.IsTrue(session.HasWork);
        await session.DisableAsync(5);
        CollectionAssert.AreEqual(new[] { "original", "original" }, attempts);
        Assert.IsFalse(session.HasWork);
    }

    [TestMethod]
    public async Task FailedHandshakeCannotArmAndLostReplyKeepsBothPotentialTargets()
    {
        var journal = new List<CpuRecovery?>();
        CpuRecovery? restored = null;
        var session = new CpuTuningSession((mode, _, prepare) =>
        {
            prepare(mode == 4 ? "original" : "performance", mode == 4 ? "performance" : "turbo");
            if (mode == 5) throw new TimeoutException();
            return Task.FromResult("performance");
        }, s => { restored = s; return Task.FromResult(""); }, journal.Add);
        await session.EnableAsync(4, new());
        await Assert.ThrowsExactlyAsync<TimeoutException>(() => session.EnableAsync(5, new()));
        Assert.IsTrue(session.NeedsRecovery);
        Assert.IsFalse(session.Armed(4) || session.Armed(5));
        Assert.IsNull(session.Active);
        await session.ReconcileAsync(5);
        Assert.IsNull(restored);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => session.EnableAsync(4, new()));
        await session.RestoreAsync();
        Assert.AreEqual(new CpuRecovery("original", "performance", "turbo"), restored);
        Assert.AreEqual(restored, journal[1]);
        Assert.IsNull(journal[2]);
        Assert.IsFalse(session.HasWork);
    }

    [TestMethod]
    public async Task TimeoutOnFirstCommitRetainsOriginalEvenWhenNoModeIsArmed()
    {
        CpuRecovery? recovered = null;
        var session = new CpuTuningSession((_, _, prepare) =>
        {
            prepare("before", "goal");
            throw new TimeoutException();
        }, s => { recovered = s; return Task.FromResult("PL1"); });
        await Assert.ThrowsExactlyAsync<TimeoutException>(() => session.EnableAsync(4, new()));
        Assert.IsTrue(session.NeedsRecovery);
        Assert.IsFalse(session.Armed(4));
        await session.DisableAsync(4);
        Assert.AreEqual(new CpuRecovery("before", "before", "goal"), recovered);
        Assert.AreEqual("PL1", session.Skipped);
        Assert.IsFalse(session.HasWork);
    }

    [TestMethod]
    public async Task CheckpointFailurePreventsAcknowledgementAndReadbackDriftDisarms()
    {
        bool allow = false;
        int acknowledgements = 0;
        var session = new CpuTuningSession((_, _, prepare) =>
        {
            prepare("before", "goal");
            acknowledgements++;
            return Task.FromResult("goal");
        }, _ => Task.FromResult(""), _ => { if (!allow) throw new IOException(); });
        await Assert.ThrowsExactlyAsync<IOException>(() => session.EnableAsync(4, new()));
        Assert.AreEqual(0, acknowledgements);
        Assert.IsFalse(session.HasWork);
        allow = true;
        await session.EnableAsync(4, new());
        session.VerifyCurrent("goal");
        Assert.ThrowsExactly<InvalidOperationException>(() => session.VerifyCurrent("changed"));
        Assert.IsTrue(session.NeedsRecovery);
        Assert.IsFalse(session.Armed(4));
        await session.RestoreAsync();
        Assert.IsFalse(session.HasWork);
    }

    [TestMethod]
    public async Task UnchangedPresetDoesNotOwnOrRestoreAnySettings()
    {
        var session = new CpuTuningSession((_, _, prepare) =>
        {
            prepare("unchanged", "unchanged");
            return Task.FromResult("unchanged");
        }, _ => throw new AssertFailedException());
        await session.EnableAsync(5, new());
        await session.DisableAsync(5);
        Assert.IsFalse(session.HasWork);
    }
}
