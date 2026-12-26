using Predex.WinUI.Controls.Pure;
using PreySense.Mode;

namespace PreySense.Tests;

[TestClass]
public class FanCurveEditHistoryTests
{
    [TestMethod]
    public void UndoRedo_OneGestureRestoresBothChannelsAndParametersWithoutAliasing()
    {
        var draft = new ContinuousFanCurve();
        var initial = draft.Copy();
        var history = new FanCurveEditHistory(draft);
        draft.CpuCurve.Duties[2] = 29;
        draft.CpuCurve.Duties[2] = 42;
        draft.GpuCurve.GpuTemps[3] = 71;
        draft.RampDownPercentPerSecond = 18;
        Assert.IsTrue(history.Record(draft));
        draft.CpuCurve.Duties[2] = 99;
        var previous = history.Undo()!;
        Assert.AreEqual(initial.CpuCurve.Duties[2], previous.CpuCurve.Duties[2]);
        Assert.AreEqual(initial.GpuCurve.GpuTemps[3], previous.GpuCurve.GpuTemps[3]);
        Assert.AreEqual(initial.RampDownPercentPerSecond, previous.RampDownPercentPerSecond);
        Assert.IsNull(history.Undo());
        previous.CpuCurve.Duties[2] = 75;
        Assert.AreEqual(initial.CpuCurve.Duties[2], history.Original.CpuCurve.Duties[2]);
        var next = history.Redo()!;
        Assert.AreEqual(42, next.CpuCurve.Duties[2]);
        Assert.AreEqual(71, next.GpuCurve.GpuTemps[3]);
        Assert.AreEqual(18, next.RampDownPercentPerSecond);
        Assert.IsNull(history.Redo());
    }

    [TestMethod]
    public void NewEditInvalidatesRedoOnlyInItsOwnProfile_NoOpKeepsRedo()
    {
        var draft = new ContinuousFanCurve();
        var a = new FanCurveEditHistory(draft);
        var b = new FanCurveEditHistory(draft);
        draft.GpuCurve.GpuDuties[4] = 71;
        a.Record(draft);
        b.Record(draft);
        draft = a.Undo()!;
        Assert.IsFalse(a.Record(draft));
        Assert.IsTrue(a.CanRedo);
        draft.HysteresisCelsius = (draft.HysteresisCelsius + 1) % 6;
        Assert.IsTrue(a.Record(draft));
        Assert.IsFalse(a.CanRedo);
        Assert.IsTrue(b.CanUndo);
    }

    [TestMethod]
    public void HistoryBoundDoesNotDiscardComparisonBaseline()
    {
        var draft = new ContinuousFanCurve();
        var history = new FanCurveEditHistory(draft);
        int original = draft.CpuCurve.Duties[0];
        for (int i = 1; i <= 70; ++i)
        {
            draft.CpuCurve.Duties[0] = i;
            history.Record(draft);
        }
        int count = 0;
        while (history.Undo() is not null) ++count;
        Assert.AreEqual(FanCurveEditHistory.MaxChanges, count);
        Assert.AreEqual(original, history.Original.CpuCurve.Duties[0]);
    }
}
