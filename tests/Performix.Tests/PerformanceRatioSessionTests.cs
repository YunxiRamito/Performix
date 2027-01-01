using PreySense.Core.Hardware;

namespace PreySense.Tests;

[TestClass]
public sealed class PerformanceRatioSessionTests
{
    private const ulong Turbo = 0x2E2E2E2E2E2E2E2EUL;
    private const ulong Performance = 0x2C2C2C2C2C2C2C2CUL;
    private const ulong Low = 0x2A2A2A2A2A2A2A2AUL;
    private const ulong Stock = 0x2C2D2E2F30303131UL;

    private sealed class Rig : ITurboTable
    {
        internal readonly PerformanceRatioSession Session;
        internal readonly List<ulong> Writes = [];
        internal ulong Table = Turbo;
        internal bool JournalPending;
        internal bool RejectAc;
        internal bool TooWarm;
        internal bool FailJournalCleanup;
        internal bool DeviceUnavailable;
        internal bool ReadUnavailable;
        internal bool FailAfterPerformance;
        internal bool LoseContactAfterLow;
        internal ulong? RejectWrite;
        private bool _exclusive;

        internal Rig()
        {
            Session = new PerformanceRatioSession(Exclusive, (profile, increasing) =>
            {
                if (TooWarm && increasing) throw new InvalidOperationException("Hot");
                if (RejectAc && profile is RatioProfile.Performance or RatioProfile.Turbo or RatioProfile.OtherAc)
                    throw new InvalidOperationException();
            }, record =>
            {
                if (record == null && FailJournalCleanup) throw new IOException();
                JournalPending = record != null;
            }, () => { });
        }

        private void Exclusive(Action<ITurboTable> operation)
        {
            if (DeviceUnavailable) throw new InvalidOperationException();
            Assert.IsFalse(_exclusive);
            _exclusive = true;
            try { operation(this); }
            finally { _exclusive = false; }
        }

        public ulong ReadTable() => ReadUnavailable ? throw new InvalidOperationException() : Table;
        public bool CanProgram() => true;

        public void Replace(ulong expected, ulong desired)
        {
            Assert.IsTrue(_exclusive);
            Assert.IsTrue(JournalPending);
            if (expected != Table) throw new InvalidOperationException();
            Writes.Add(desired);
            if (RejectWrite == desired) throw new InvalidOperationException();
            Table = desired;
            if (desired == Performance && FailAfterPerformance) throw new InvalidOperationException();
            if (desired == Low && LoseContactAfterLow)
            {
                ReadUnavailable = true;
                throw new InvalidOperationException();
            }
        }

        internal void AssertArmed(ulong table)
        {
            Assert.AreEqual(table, Table);
            Assert.AreEqual<int?>((int)(table & 255), Session.ActiveRatio);
            Assert.AreEqual(table == Performance, Session.Active);
            Assert.IsTrue(Session.Armed);
            Assert.IsTrue(Session.HasWork);
            Assert.IsTrue(JournalPending);
            Assert.IsFalse(Session.NeedsRecovery);
            Assert.IsFalse(Session.ExternalChange);
        }

        internal void AssertStopped()
        {
            Assert.IsFalse(Session.Active);
            Assert.IsNull(Session.ActiveRatio);
            Assert.IsFalse(Session.Armed);
            Assert.IsFalse(Session.NeedsRecovery);
            Assert.IsFalse(Session.HasWork);
            Assert.IsFalse(JournalPending);
        }

        internal void AssertNeedsRecovery(ulong current)
        {
            Assert.IsFalse(Session.Armed);
            Assert.IsFalse(Session.Active);
            Assert.IsTrue(Session.NeedsRecovery);
            Assert.IsTrue(Session.HasWork);
            Assert.IsTrue(JournalPending);
            Assert.AreEqual(current, Table);
        }
    }

    [TestMethod]
    public void WindowsPowerFallbackIgnoresSteadyStateAndBoundsRecheckAttempts()
    {
        var watch = new RatioSupplyWatch();
        Assert.IsFalse(watch.ShouldCheck(true));
        Assert.IsFalse(watch.ShouldCheck(null));
        Assert.IsTrue(watch.ShouldCheck(false));
        watch.Confirm(false);
        for (int i = 0; i < 10; i++) Assert.IsFalse(watch.ShouldCheck(false));
        for (int i = 0; i < 3; i++) Assert.IsTrue(watch.ShouldCheck(true));
        Assert.IsFalse(watch.ShouldCheck(true));
        Assert.IsFalse(watch.ShouldCheck(null));
        Assert.IsFalse(watch.ShouldCheck(true));
        Assert.IsFalse(watch.ShouldCheck(false));
        Assert.IsTrue(watch.ShouldCheck(true));
        watch.Confirm(true);
        Assert.IsFalse(watch.ShouldCheck(true));
        Assert.IsTrue(watch.ShouldCheck(false));
    }

    [TestMethod]
    public void StartupAndExitNeverApplyAnUnarmedProfile()
    {
        var rig = new Rig();
        rig.Session.Reconcile(RatioProfile.Performance);
        rig.Session.Reconcile(RatioProfile.Battery);
        rig.Session.Reconcile(RatioProfile.Turbo);
        rig.Session.Disable();
        rig.Session.Exit();
        rig.AssertStopped();
        Assert.IsFalse(rig.Session.ExternalChange);
        Assert.IsEmpty(rig.Writes);
    }

    [TestMethod]
    public void PerformanceBatteryPerformanceTurboExitChangesOnlyWhenNeeded()
    {
        var rig = new Rig();
        var session = rig.Session;
        session.Enable();
        session.Verify(Performance);
        session.Reconcile(RatioProfile.Performance);
        rig.AssertArmed(Performance);

        rig.RejectAc = true;
        session.Reconcile(RatioProfile.Battery);
        session.Reconcile(RatioProfile.Battery);
        rig.AssertArmed(Low);

        rig.RejectAc = false;
        session.Reconcile(RatioProfile.Performance);
        rig.AssertArmed(Performance);
        session.Reconcile(RatioProfile.Turbo);
        session.Reconcile(RatioProfile.Turbo);
        rig.AssertArmed(Turbo);

        session.Exit();
        session.Exit();
        session.Reconcile(RatioProfile.Performance);
        rig.AssertStopped();
        Assert.AreEqual(Low, rig.Table);
        CollectionAssert.AreEqual(new[] { Performance, Low, Performance, Turbo, Low }, rig.Writes);
    }

    [TestMethod]
    public void ExitingOnBatteryKeeps42WithoutWritingTwice()
    {
        var rig = new Rig();
        rig.Session.Enable();
        rig.RejectAc = true;
        rig.Session.Reconcile(RatioProfile.Battery);
        rig.AssertArmed(Low);
        rig.Session.Exit();
        rig.AssertStopped();
        Assert.AreEqual(Low, rig.Table);
        CollectionAssert.AreEqual(new[] { Performance, Low }, rig.Writes);
    }

    [TestMethod]
    public void ANewSessionCanStartFromThePreviousExitTable()
    {
        var rig = new Rig();
        rig.Session.Enable();
        rig.Session.Exit();
        rig.AssertStopped();
        Assert.AreEqual(Low, rig.Table);
        rig.Session.Enable();
        rig.AssertArmed(Performance);
        rig.Session.Reconcile(RatioProfile.Turbo);
        rig.AssertArmed(Turbo);
        rig.Session.Disable();
        rig.AssertStopped();
        Assert.AreEqual(Low, rig.Table);
        CollectionAssert.AreEqual(new[] { Performance, Low, Performance, Turbo, Low }, rig.Writes);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void OtherAcAndManualStopRestoreTheOriginalTable(bool startAt42)
    {
        ulong original = startAt42 ? Low : Turbo;
        var rig = new Rig { Table = original };
        rig.Session.Enable();
        rig.Session.Reconcile(RatioProfile.OtherAc);
        rig.Session.Reconcile(RatioProfile.OtherAc);
        rig.AssertArmed(original);
        rig.Session.Reconcile(RatioProfile.Performance);
        rig.Session.Disable();
        rig.Session.Disable();
        rig.Session.Exit();
        rig.AssertStopped();
        Assert.AreEqual(original, rig.Table);
        CollectionAssert.AreEqual(new[] { Performance, original, Performance, original }, rig.Writes);
    }

    [TestMethod]
    public void UnsupportedStartingTableNeverBecomesOwned()
    {
        foreach (ulong initial in new[] { Performance, Stock, Low + 1, Turbo - (1UL << 56) })
        {
            var rig = new Rig { Table = initial };
            Assert.ThrowsExactly<InvalidOperationException>(rig.Session.Enable);
            rig.Session.Exit();
            rig.AssertStopped();
            Assert.IsEmpty(rig.Writes);
            Assert.AreEqual(initial, rig.Table);
        }
    }

    [TestMethod]
    public void VerifiedExternalChangeDisarmsWithoutOverwritingTheObservedTable()
    {
        foreach (ulong external in new[] { Stock, Turbo, Low })
        {
            var rig = new Rig();
            rig.Session.Enable();
            rig.Table = external;
            rig.Session.Verify(external);
            Assert.IsTrue(rig.Session.ExternalChange);
            rig.AssertStopped();
            rig.Session.Reconcile(RatioProfile.Battery);
            rig.Session.Reconcile(RatioProfile.Performance);
            rig.Session.Disable();
            rig.Session.Exit();
            Assert.AreEqual(external, rig.Table);
            CollectionAssert.AreEqual(new[] { Performance }, rig.Writes);
        }
    }

    [TestMethod]
    public void BatteryAndTurboCheckOwnershipEvenWhenPerformanceIsInactive()
    {
        foreach (var profile in new[] { RatioProfile.Battery, RatioProfile.Turbo })
        {
            var rig = new Rig();
            rig.Session.Enable();
            rig.Session.Reconcile(profile);
            rig.Table = Stock;
            rig.Session.Verify(Stock);
            Assert.IsTrue(rig.Session.ExternalChange);
            rig.AssertStopped();
            rig.Session.Exit();
            Assert.AreEqual(Stock, rig.Table);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ExternalTableIsPreservedWhenLeavingPerformanceOrExiting(bool exiting)
    {
        var rig = new Rig();
        rig.Session.Enable();
        rig.Table = Stock;
        if (exiting) rig.Session.Exit();
        else rig.Session.Reconcile(RatioProfile.Battery);
        Assert.IsTrue(rig.Session.ExternalChange);
        rig.AssertStopped();
        rig.Session.Reconcile(RatioProfile.Performance);
        Assert.AreEqual(Stock, rig.Table);
        CollectionAssert.AreEqual(new[] { Performance }, rig.Writes);
    }

    [TestMethod]
    public void IncompleteObservationPausesAndKeepsTheOwnedChangeRecoverable()
    {
        foreach (ulong invalid in new[] { Performance & ~0xFFUL, Performance | (0xFFUL << 56) })
        {
            var rig = new Rig();
            rig.Session.Enable();
            Assert.ThrowsExactly<InvalidOperationException>(() => rig.Session.Verify(invalid));
            rig.AssertNeedsRecovery(Performance);
            Assert.IsFalse(rig.Session.ExternalChange);
            CollectionAssert.AreEqual(new[] { Performance }, rig.Writes);
            rig.Session.Disable();
            rig.AssertStopped();
            Assert.AreEqual(Turbo, rig.Table);
        }
    }

    [TestMethod]
    public void RecoveryRetryAfterAnotherControllerTookOverPreservesItsTable()
    {
        var rig = new Rig();
        rig.Session.Enable();
        rig.DeviceUnavailable = true;
        Assert.ThrowsExactly<InvalidOperationException>(rig.Session.Disable);
        rig.AssertNeedsRecovery(Performance);
        rig.Table = Stock;
        rig.DeviceUnavailable = false;
        rig.Session.Exit();
        Assert.IsTrue(rig.Session.ExternalChange);
        rig.AssertStopped();
        Assert.AreEqual(Stock, rig.Table);
        CollectionAssert.AreEqual(new[] { Performance }, rig.Writes);
    }

    [TestMethod]
    public void ReentryDoesNotTakeOverAnExternallySelected44()
    {
        var rig = new Rig();
        rig.Session.Enable();
        rig.Session.Reconcile(RatioProfile.OtherAc);
        rig.Table = Performance;
        rig.Session.Reconcile(RatioProfile.Performance);
        Assert.IsTrue(rig.Session.ExternalChange);
        rig.Session.Disable();
        rig.AssertStopped();
        Assert.AreEqual(Performance, rig.Table);
        CollectionAssert.AreEqual(new[] { Performance, Turbo }, rig.Writes);
    }

    [TestMethod]
    public void FailedInitialOpenNeverArmsTheSession()
    {
        var rig = new Rig { DeviceUnavailable = true };
        Assert.ThrowsExactly<InvalidOperationException>(rig.Session.Enable);
        rig.DeviceUnavailable = false;
        rig.Session.Reconcile(RatioProfile.Performance);
        rig.AssertStopped();
        Assert.IsEmpty(rig.Writes);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void InitialWriteThatTookEffectBeforeFailingRollsBackToTheExactOriginal(bool startAt42)
    {
        ulong original = startAt42 ? Low : Turbo;
        var rig = new Rig { Table = original, FailAfterPerformance = true };
        Assert.ThrowsExactly<InvalidOperationException>(rig.Session.Enable);
        rig.AssertStopped();
        rig.FailAfterPerformance = false;
        rig.Session.Reconcile(RatioProfile.Performance);
        Assert.AreEqual(original, rig.Table);
        CollectionAssert.AreEqual(new[] { Performance, original }, rig.Writes);
    }

    [TestMethod]
    public void FailedInitialRollbackRequiresExplicitRecovery()
    {
        var rig = new Rig { FailAfterPerformance = true, RejectWrite = Turbo };
        Assert.ThrowsExactly<InvalidOperationException>(rig.Session.Enable);
        rig.AssertNeedsRecovery(Performance);
        rig.RejectWrite = null;
        rig.Session.Disable();
        rig.AssertStopped();
        Assert.AreEqual(Turbo, rig.Table);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void GuardRejectingReentryAtBaselineStillAllowsAppropriate42Cap(bool exit)
    {
        var rig = new Rig();
        rig.Session.Enable();
        rig.Session.Reconcile(RatioProfile.Turbo);
        rig.RejectAc = true;
        Assert.ThrowsExactly<InvalidOperationException>(() => rig.Session.Reconcile(RatioProfile.Performance));
        rig.RejectAc = false;
        rig.Session.Reconcile(RatioProfile.Performance);
        rig.AssertNeedsRecovery(Turbo);
        if (exit) rig.Session.Exit();
        else rig.Session.OnBattery();
        rig.AssertStopped();
        Assert.AreEqual(Low, rig.Table);
        CollectionAssert.AreEqual(new[] { Performance, Turbo, Low }, rig.Writes);
    }

    [TestMethod]
    public void ThermalLimitDoesNotBlockReductionsOrResumeAfterFailedIncrease()
    {
        var rig = new Rig { TooWarm = true };
        rig.Session.Enable();
        rig.AssertArmed(Performance);
        rig.Session.OnBattery();
        rig.AssertArmed(Low);
        Assert.ThrowsExactly<InvalidOperationException>(() => rig.Session.Reconcile(RatioProfile.Turbo));
        rig.AssertNeedsRecovery(Low);
        rig.Session.OnBattery();
        rig.AssertStopped();
        CollectionAssert.AreEqual(new[] { Performance, Low }, rig.Writes);
    }

    [TestMethod]
    public void FailedCleanupCannotPermitReclaimOfAnExternalTable()
    {
        var rig = new Rig();
        rig.Session.Enable();
        rig.Table = Stock;
        rig.FailJournalCleanup = true;
        Assert.ThrowsExactly<IOException>(() => rig.Session.Verify(Stock));
        Assert.IsTrue(rig.Session.ExternalChange);
        Assert.IsTrue(rig.JournalPending);
        Assert.IsFalse(rig.Session.HasWork);
        rig.Table = Performance;
        rig.Session.OnBattery();
        rig.Session.Exit();
        CollectionAssert.AreEqual(new[] { Performance }, rig.Writes);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RestoreFailureInsideOrBeforeExclusiveOperationCanBeRetried(bool failOpen)
    {
        var rig = new Rig();
        rig.Session.Enable();
        rig.DeviceUnavailable = failOpen;
        if (!failOpen) rig.RejectWrite = Turbo;
        Assert.ThrowsExactly<InvalidOperationException>(() => rig.Session.Reconcile(RatioProfile.OtherAc));
        rig.AssertNeedsRecovery(Performance);
        rig.DeviceUnavailable = false;
        rig.RejectWrite = null;
        rig.Session.Disable();
        rig.AssertStopped();
        Assert.AreEqual(Turbo, rig.Table);
        rig.Session.Reconcile(RatioProfile.Performance);
        Assert.AreEqual(Turbo, rig.Table);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Rejected42CanBeRetriedByExitWithoutFirstRestoring46(bool exiting)
    {
        var rig = new Rig();
        rig.Session.Enable();
        rig.RejectWrite = Low;
        if (exiting) Assert.ThrowsExactly<InvalidOperationException>(rig.Session.Exit);
        else Assert.ThrowsExactly<InvalidOperationException>(() => rig.Session.Reconcile(RatioProfile.Battery));
        rig.AssertNeedsRecovery(Performance);
        rig.RejectWrite = null;
        rig.Session.Exit();
        rig.AssertStopped();
        Assert.AreEqual(Low, rig.Table);
        CollectionAssert.AreEqual(new[] { Performance, Low, Low }, rig.Writes);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void LostResponseAfter42MustNeverBounceBackToAHigherRatio(bool exiting, bool retryViaStop)
    {
        var rig = new Rig();
        rig.Session.Enable();
        rig.LoseContactAfterLow = true;
        if (exiting) Assert.ThrowsExactly<InvalidOperationException>(rig.Session.Exit);
        else Assert.ThrowsExactly<InvalidOperationException>(() => rig.Session.Reconcile(RatioProfile.Battery));
        rig.AssertNeedsRecovery(Low);
        rig.LoseContactAfterLow = rig.ReadUnavailable = false;
        if (retryViaStop) rig.Session.Disable();
        else rig.Session.Exit();
        rig.AssertStopped();
        Assert.AreEqual(Low, rig.Table);
        CollectionAssert.AreEqual(new[] { Performance, Low }, rig.Writes);
    }
}
