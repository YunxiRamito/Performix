using PreySense.Core.Hardware;

namespace PreySense.Tests;

[TestClass]
public sealed class TurboRatioTrialTests
{
    private const ulong Original = 0x2E2E2E2E2E2E2E2EUL;
    private const ulong Target = 0x2C2C2C2C2C2C2C2CUL;
    private const ulong Stock = 0x2C2D2E2F30303131UL;

    // Record requests separately from observed hardware state. A driver can
    // report failure after a change, or return success without changing a bit.
    private sealed class Table : ITurboTable
    {
        internal ulong Current = Original;
        internal ulong? Observed;
        internal bool Programmable = true;
        internal bool Pending;
        internal bool ReadFailure;
        internal bool UnjournaledWrite;
        internal bool PrematureClear;
        internal readonly List<(ulong Expected, ulong Desired)> Requests = [];
        internal Action<ulong>? OnWrite;

        public bool CanProgram() => Programmable;

        public ulong ReadTable()
        {
            if (ReadFailure) throw new InvalidOperationException();
            Observed = Current;
            return Current;
        }

        public void Replace(ulong expected, ulong desired)
        {
            Requests.Add((expected, desired));
            UnjournaledWrite |= !Pending;
            if (Current != expected) throw new InvalidOperationException();
            Observed = null;
            if (OnWrite != null) OnWrite(desired);
            else Current = desired;
        }

        internal void Journal(bool active)
        {
            if (!active && Requests.Count > 0 && Observed != Original) PrematureClear = true;
            Pending = active;
        }

        internal TurboRatioTrial Trial(Action? guard = null, Action<bool>? journal = null, Action? settle = null) =>
            new(this, guard ?? (() => { }), journal ?? Journal, settle ?? (() => { }));

        internal void AssertRoundTrip()
        {
            CollectionAssert.AreEqual(new[] { (Original, Target), (Target, Original) }, Requests);
            Assert.AreEqual(Original, Current);
            Assert.AreEqual<ulong?>(Original, Observed);
            Assert.IsFalse(UnjournaledWrite);
            Assert.IsFalse(PrematureClear);
            Assert.IsFalse(Pending);
        }
    }

    [TestMethod]
    public void ConcurrentSelectionBeforeFirstNativeWriteIsNotOursToRestore()
    {
        var table = new Table();
        table.OnWrite = _ =>
        {
            table.Current = Target;
            throw new TurboWriteNotStarted("External selection");
        };
        Assert.ThrowsExactly<TurboWriteNotStarted>(table.Trial().Run);
        Assert.HasCount(1, table.Requests);
        Assert.AreEqual(Target, table.Current);
        Assert.IsFalse(table.Pending);
    }

    [TestMethod]
    public void TrialVerifiesTargetBeforeSettlingAndRestorationBeforeClearingJournal()
    {
        var table = new Table();
        bool confirmed = false;
        table.Trial(settle: () =>
        {
            confirmed = table.Pending && table.Observed == Target && table.Current == Target;
        }).Run();
        Assert.IsTrue(confirmed);
        table.AssertRoundTrip();
    }

    [TestMethod]
    public void UnexpectedInitialTableNeverBecomesOwnedEvenWhenAlreadyAtTarget()
    {
        foreach (ulong initial in new[] { Target, Stock, Original - 1, Original - (1UL << 56), 0UL, ulong.MaxValue })
        {
            var table = new Table { Current = initial };
            Assert.ThrowsExactly<InvalidOperationException>(table.Trial().Run);
            Assert.IsEmpty(table.Requests);
            Assert.AreEqual(initial, table.Current);
            Assert.IsFalse(table.Pending);
        }
    }

    [TestMethod]
    public void ReadOnlyOrUnavailableTableNeverTriggersAWrite()
    {
        foreach (var table in new[] { new Table { Programmable = false }, new Table { ReadFailure = true } })
        {
            Assert.ThrowsExactly<InvalidOperationException>(table.Trial().Run);
            Assert.IsEmpty(table.Requests);
            Assert.IsFalse(table.Pending);
        }
    }

    [TestMethod]
    public void GuardFailureAtEntryOrOnRecheckBlocksTheWrite()
    {
        foreach (bool initiallyAllowed in new[] { false, true })
        {
            var table = new Table();
            bool allowed = initiallyAllowed;
            var trial = table.Trial(guard: () =>
            {
                if (!allowed) throw new InvalidOperationException();
                allowed = false;
            });
            Assert.ThrowsExactly<InvalidOperationException>(trial.Run);
            Assert.IsEmpty(table.Requests);
            Assert.AreEqual(Original, table.Current);
        }
    }

    [TestMethod]
    public void JournalFailurePreventsTheFirstWrite()
    {
        var table = new Table();
        var trial = table.Trial(journal: active =>
        {
            if (active) throw new InvalidOperationException();
        });
        Assert.ThrowsExactly<InvalidOperationException>(trial.Run);
        Assert.IsEmpty(table.Requests);
    }

    [TestMethod]
    public void WriteRejectedOrSilentlyIgnoredNeverIssuesAnUnnecessaryRestore()
    {
        foreach (bool throws in new[] { false, true })
        {
            var table = new Table();
            table.OnWrite = _ => { if (throws) throw new InvalidOperationException(); };
            bool settled = false;
            Assert.ThrowsExactly<InvalidOperationException>(table.Trial(settle: () => settled = true).Run);
            Assert.IsFalse(settled);
            CollectionAssert.AreEqual(new[] { (Original, Target) }, table.Requests);
            Assert.AreEqual(Original, table.Current);
            Assert.IsFalse(table.Pending);
            Assert.IsFalse(table.PrematureClear);
        }
    }

    [TestMethod]
    public void FailureAfterApplyingTargetStillRestoresAndVerifiesOriginal()
    {
        var table = new Table();
        table.OnWrite = desired =>
        {
            table.Current = desired;
            if (desired == Target) throw new InvalidOperationException();
        };
        Assert.ThrowsExactly<InvalidOperationException>(table.Trial().Run);
        table.AssertRoundTrip();
    }

    [TestMethod]
    public void InterruptedSettleStillRestoresAndVerifiesOriginal()
    {
        var table = new Table();
        var trial = table.Trial(settle: () => throw new InvalidOperationException());
        Assert.ThrowsExactly<InvalidOperationException>(trial.Run);
        table.AssertRoundTrip();
    }

    [TestMethod]
    public void ExternalChangeDuringSettleIsNotOverwritten()
    {
        foreach (ulong external in new[] { Stock, Target + 1, Target + (1UL << 56) })
        {
            var table = new Table();
            var trial = table.Trial(settle: () => table.Current = external);
            Assert.ThrowsExactly<InvalidOperationException>(trial.Run);
            Assert.AreEqual(external, table.Current);
            CollectionAssert.AreEqual(new[] { (Original, Target) }, table.Requests);
            Assert.IsTrue(table.Pending);
        }
    }

    [TestMethod]
    public void LostReadAccessLeavesJournalAndDoesNotBlindlyRestore()
    {
        var table = new Table();
        var trial = table.Trial(settle: () => table.ReadFailure = true);
        Assert.ThrowsExactly<InvalidOperationException>(trial.Run);
        CollectionAssert.AreEqual(new[] { (Original, Target) }, table.Requests);
        Assert.IsTrue(table.Pending);
    }

    [TestMethod]
    public void FailedOrIgnoredRestoreCannotBeReportedAsSuccess()
    {
        foreach (bool throws in new[] { false, true })
        {
            var table = new Table();
            table.OnWrite = desired =>
            {
                if (desired == Target) table.Current = Target;
                else if (throws) throw new InvalidOperationException();
            };
            Assert.ThrowsExactly<InvalidOperationException>(table.Trial().Run);
            Assert.AreEqual(Target, table.Current);
            Assert.IsTrue(table.Pending);
            Assert.IsFalse(table.PrematureClear);
            Assert.IsTrue(table.Requests.Contains((Target, Original)));
        }
    }
}
