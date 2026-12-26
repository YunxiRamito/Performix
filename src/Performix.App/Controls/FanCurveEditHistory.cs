using System;
using System.Collections.Generic;
using PreySense.Mode;

namespace Predex.WinUI.Controls.Pure;

/// <summary>One history per draft. A pointer gesture contributes one immutable snapshot.</summary>
internal sealed class FanCurveEditHistory
{
    internal const int MaxChanges = 50;
    private readonly List<ContinuousFanCurve> _steps = new();
    private int _index;
    public ContinuousFanCurve Original { get; }
    public bool CanUndo => _index > 0;
    public bool CanRedo => _index + 1 < _steps.Count;

    public FanCurveEditHistory(ContinuousFanCurve curve)
    {
        Original = curve.Copy();
        _steps.Add(Original);
    }

    public bool Record(ContinuousFanCurve curve)
    {
        var current = _steps[_index];
        if (current.CpuCurve.Temps.AsSpan().SequenceEqual(curve.CpuCurve.Temps)
            && current.CpuCurve.Duties.AsSpan().SequenceEqual(curve.CpuCurve.Duties)
            && current.GpuCurve.GpuTemps.AsSpan().SequenceEqual(curve.GpuCurve.GpuTemps)
            && current.GpuCurve.GpuDuties.AsSpan().SequenceEqual(curve.GpuCurve.GpuDuties)
            && current.RampUpPercentPerSecond == curve.RampUpPercentPerSecond
            && current.RampDownPercentPerSecond == curve.RampDownPercentPerSecond
            && current.HysteresisCelsius == curve.HysteresisCelsius)
            return false;

        _steps.RemoveRange(_index + 1, _steps.Count - _index - 1);
        _steps.Add(curve.Copy());
        if (_steps.Count > MaxChanges + 1) _steps.RemoveAt(0);
        _index = _steps.Count - 1;
        return true;
    }

    public ContinuousFanCurve? Undo() => CanUndo ? _steps[--_index].Copy() : null;
    public ContinuousFanCurve? Redo() => CanRedo ? _steps[++_index].Copy() : null;
}
