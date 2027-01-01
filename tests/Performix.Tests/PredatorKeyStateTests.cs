using PreySense.Frontend.Services;

namespace PreySense.Tests;

[TestClass]
public sealed class PredatorKeyStateTests
{
    private readonly PredatorKeyState _key = new();
    private PredatorKeyAction Physical(bool down, long time) =>
        _key.Handle(0x75, true, 0xFF, down, !down, time);

    [TestMethod]
    public void PressTogglesOnceAndReleaseIsConsumed()
    {
        Assert.AreEqual(PredatorKeyAction.Toggle, Physical(true, 10));
        Assert.AreEqual(PredatorKeyAction.Consume, Physical(true, 15));
        Assert.IsTrue(_key.Held);
        Assert.AreEqual(PredatorKeyAction.Consume, Physical(false, 100));
        Assert.IsFalse(_key.Held);
        Assert.AreEqual(PredatorKeyAction.Toggle, Physical(true, 240));
    }

    [TestMethod]
    public void MissingPressLongPressAndDuplicateReleasesDoNotLeakBreak()
    {
        Assert.AreEqual(PredatorKeyAction.Consume, Physical(false, 2));
        Assert.AreEqual(PredatorKeyAction.Toggle, Physical(true, 100));
        Assert.AreEqual(PredatorKeyAction.Consume, Physical(false, 6000));
        Assert.AreEqual(PredatorKeyAction.Consume, Physical(false, 6010));
        Assert.IsFalse(_key.Held);
    }

    [TestMethod]
    public void NonExtendedScanAndOtherKeysPassThroughWithoutCancellingChords()
    {
        Physical(true, 0);
        Assert.AreEqual(PredatorKeyAction.Pass, _key.Handle(0x75, false, 0xFF, false, true, 5));
        Assert.AreEqual(PredatorKeyAction.Pass, _key.Handle(0x13, false, 'R', true, false, 20));
        Assert.IsTrue(_key.Held);
        Assert.AreEqual(PredatorKeyAction.Pass, _key.Handle(0x02, false, '1', true, false, 4000));
        Assert.IsFalse(_key.Held);
    }

    [TestMethod]
    public void SyntheticVirtualKeyKeepsItsExistingBehavior()
    {
        Assert.AreEqual(PredatorKeyAction.Toggle, _key.Handle(0, false, 0xCC, true, false, 10));
        Assert.AreEqual(PredatorKeyAction.Pass, _key.Handle(0, false, 0xCC, false, true, 20));
        Assert.IsFalse(_key.Held);
    }
}
