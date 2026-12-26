using PreySense.Mode;

namespace PreySense.Tests;

/// <summary>Pure-logic tests for the GHelper-compatible continuous fan curve.</summary>
[TestClass]
public sealed class ContinuousFanCurveTests
{
    private static GHelperFanCurve Curve(int[] temps, int[] duties)
    {
        var curve = GHelperFanCurve.Default(1);
        curve.Temps = temps;
        curve.Duties = duties;
        curve.GpuTemps = (int[])temps.Clone();
        curve.GpuDuties = (int[])duties.Clone();
        curve.Normalize();
        return curve;
    }

    private static ContinuousFanCurve Continuous(GHelperFanCurve curve) => new()
    {
        CpuCurve = curve.Copy(),
        GpuCurve = curve.Copy(),
        RampUpPercentPerSecond = 8,
        RampDownPercentPerSecond = 4,
        HysteresisCelsius = 0
    };

    [TestMethod]
    public void InterpolatesLinearlyBetweenGHelperPoints()
    {
        // Default Balanced table: 58,61,64,68,72,77,81,98 °C / 8,17,22,26,34,41,48,69 %.
        var curve = GHelperFanCurve.Default(1);
        Assert.AreEqual(8, curve.Interpolate(58));
        Assert.AreEqual(17, curve.Interpolate(61));
        Assert.AreEqual(14, curve.Interpolate(60));
        Assert.AreEqual(69, curve.Interpolate(98));
    }

    [TestMethod]
    public void ClampsOutsideTheCurveRange()
    {
        var curve = GHelperFanCurve.Default(1);
        Assert.AreEqual(8, curve.Interpolate(0));
        Assert.AreEqual(69, curve.Interpolate(125));
    }

    [TestMethod]
    public void FixFanCurve_MakesTemperaturesStrictlyIncreasingBySix()
    {
        // Port of GHelper FixFanCurve: curve[i] <= previous -> previous + 6.
        int[] fixedTemps = GHelperFanCurve.FixTemperatures([60, 60, 61, 62, 63, 64, 65, 66]);
        for (int i = 1; i < fixedTemps.Length; i++)
            Assert.IsGreaterThanOrEqualTo(6, fixedTemps[i] - fixedTemps[i - 1]);
    }

    [TestMethod]
    public void FixFanCurve_PrependsThirtyDegreeAnchorWhenCurveStartsHot()
    {
        // Balanced default starts at 58 °C -> GHelper prepends the (30 °C, 0 %) anchor.
        int[] fixedTemps = GHelperFanCurve.FixTemperatures([58, 61, 64, 68, 72, 77, 81, 98]);
        Assert.AreEqual(30, fixedTemps[0]);
        Assert.AreEqual(58, fixedTemps[1]);
        Assert.AreEqual(81, fixedTemps[^1]); // the last (98) point is pushed out by the prepended anchor
    }

    [TestMethod]
    public void FixFanCurve_ClampsDutiesToZeroHundred()
    {
        int[] duties = GHelperFanCurve.FixDuties([-10, 0, 25, 50, 75, 120, 150, 200]);
        CollectionAssert.AreEqual(new[] { 0, 0, 25, 50, 75, 100, 100, 100 }, duties);
    }

    [TestMethod]
    public void DefaultCurvesMatchGHelperTables()
    {
        var balanced = GHelperFanCurve.Default(1);
        CollectionAssert.AreEqual(new[] { 58, 61, 64, 68, 72, 77, 81, 98 }, balanced.Temps);
        CollectionAssert.AreEqual(new[] { 8, 17, 22, 26, 34, 41, 48, 69 }, balanced.Duties);

        var turbo = GHelperFanCurve.Default(4);
        CollectionAssert.AreEqual(new[] { 30, 63, 68, 72, 76, 80, 84, 98 }, turbo.Temps);
        CollectionAssert.AreEqual(new[] { 17, 26, 34, 41, 52, 67, 81, 90 }, turbo.Duties);

        var silent = GHelperFanCurve.Default(0);
        CollectionAssert.AreEqual(new[] { 30, 49, 59, 66, 71, 80, 90, 100 }, silent.Temps);
        CollectionAssert.AreEqual(new[] { 0, 0, 3, 12, 20, 28, 34, 41 }, silent.Duties);
    }

    [TestMethod]
    public void BytesRoundTripToTheGHelperSixteenByteForm()
    {
        var curve = Curve([30, 63, 68, 72, 76, 80, 84, 98], [17, 26, 34, 41, 52, 67, 81, 90]);
        byte[] bytes = curve.ToBytes();
        Assert.HasCount(16, bytes);
        Assert.AreEqual(30, bytes[0]);
        Assert.AreEqual(17, bytes[8]);
        var restored = new GHelperFanCurve
        {
            Temps = bytes[..8].Select(b => (int)b).ToArray(),
            Duties = bytes[8..].Select(b => (int)b).ToArray()
        };
        restored.Normalize();
        CollectionAssert.AreEqual(curve.Temps, restored.Temps);
        CollectionAssert.AreEqual(curve.Duties, restored.Duties);
    }

    [TestMethod]
    public void RampsUpFasterThanItFalls()
    {
        var curve = Continuous(Curve([30, 40, 46, 52, 60, 70, 80, 90], [0, 10, 25, 40, 60, 75, 90, 100]));

        var first = curve.Evaluate(100, 0, 1000);
        Assert.AreEqual(100, first.CpuDuty);

        var falling = curve.Evaluate(40, 0, 2000);
        Assert.AreEqual(96, falling.CpuDuty); // 4 %/s fall limit from 100

        var rising = Continuous(Curve([30, 40, 46, 52, 60, 70, 80, 90], [0, 10, 25, 40, 60, 75, 90, 100]));
        Assert.AreEqual(10, rising.Evaluate(40, 0, 1000).CpuDuty);
        Assert.AreEqual(18, rising.Evaluate(100, 0, 2000).CpuDuty); // 8 %/s rise limit
    }

    [TestMethod]
    public void HysteresisIgnoresSmallTemperatureWiggles()
    {
        var curve = Continuous(Curve([30, 40, 46, 52, 60, 70, 80, 90], [0, 10, 25, 40, 60, 75, 90, 100]));
        curve.HysteresisCelsius = 2;
        curve.RampUpPercentPerSecond = 50;
        curve.RampDownPercentPerSecond = 50;

        Assert.AreEqual(40, curve.Evaluate(52, 0, 1000).CpuDuty);
        Assert.AreEqual(40, curve.Evaluate(53, 0, 2000).CpuDuty); // inside the 2 °C band
        Assert.IsGreaterThan(40, curve.Evaluate(55, 0, 3000).CpuDuty);
    }

    [TestMethod]
    public void SlewRateIsClampedToTheConfiguredMaximum()
    {
        var curve = Continuous(Curve([30, 40, 46, 52, 60, 70, 80, 90], [0, 10, 25, 40, 60, 75, 90, 100]));
        curve.Evaluate(40, 0, 1000);
        Assert.IsLessThanOrEqualTo(14, curve.Evaluate(100, 0, 1400).CpuDuty);
    }

    [TestMethod]
    public void QuietToTurboKeepsBothCommandsAndUsesTheNewRampRates()
    {
        var curve = new ContinuousFanCurve
        {
            CpuCurve = GHelperFanCurve.Default(5), GpuCurve = GHelperFanCurve.Default(5),
            RampUpPercentPerSecond = 10, RampDownPercentPerSecond = 4
        };
        curve.StartFrom(19, 75, 0);
        Assert.AreEqual((19, 75), curve.Evaluate(80, 50, 0));
        Assert.AreEqual((29, 71), curve.Evaluate(80, 50, 1000));
        Assert.AreEqual((29, 71), curve.Evaluate(80, 50, 1000));
        Assert.AreEqual((44, 65), curve.Evaluate(80, 50, 30000));
    }

    [TestMethod]
    public void FractionalStepsAccumulateAndRpmTrimCannotBypassTheRamp()
    {
        var curve = new ContinuousFanCurve { RampUpPercentPerSecond = 1 };
        curve.StartFrom(10, 10, 0);
        for (int i = 1; i <= 10; i++)
            curve.Evaluate(80, 80, i * 100, 3529, 3529, true);
        Assert.AreEqual((11, 11), curve.Evaluate(80, 80, 1000, 3529, 3529, true));
    }

    [TestMethod]
    public void PerformanceTransitionUsesSmallStepsBetweenRealSensorSamples()
    {
        var curve = new ContinuousFanCurve { RampUpPercentPerSecond = 8, RampDownPercentPerSecond = 3 };
        curve.CpuCurve = Curve([30, 52, 60, 68, 74, 80, 85, 92], [20, 26, 35, 47, 59, 72, 82, 98]);
        curve.StartFrom(22, 16, 0);
        var initial = curve.EvaluateForControl(80, 65, 0, null, null, FanSchedulerSettings.Default);
        Assert.AreEqual((22, 16), initial);
        var commands = new List<int> { initial.CpuDuty };
        for (int i = 1; i <= 44; i++)
        {
            var step = i % 4 == 0
                ? curve.EvaluateForControl(80, 65, i * 250, null, null, FanSchedulerSettings.Default)
                : curve.ContinueRamp(i * 250);
            int next = step?.CpuDuty ?? commands[^1];
            Assert.IsTrue(next >= commands[^1] && next <= commands[^1] + 2);
            commands.Add(next);
        }
        Assert.IsTrue(commands[4] - commands[0] < commands[12] - commands[8]);
        Assert.AreEqual(8, commands[12] - commands[8]);
        Assert.IsTrue(commands[32] - commands[28] < 8);
        Assert.AreEqual(72, commands[^1]);
        Assert.IsFalse(curve.IsRamping);
        curve.EvaluateForControl(50, 50, 12000, null, null, FanSchedulerSettings.Default);
        Assert.IsTrue(curve.IsRamping);
        Assert.IsNull(curve.ContinueRamp(15000));
        Assert.IsFalse(curve.IsRamping);
    }

    [TestMethod]
    public void RampCannotOutliveAResetOrLowerTheSafetyFloor()
    {
        var curve = new ContinuousFanCurve();
        curve.StartFrom(80, 80, 0);
        curve.EvaluateForControl(85, 85, 0, null, null, FanSchedulerSettings.Default);
        for (int i = 1; i <= 20; i++)
        {
            if (i % 4 == 0)
                curve.EvaluateForControl(85, 85, i * 250, null, null, FanSchedulerSettings.Default);
            var step = curve.ContinueRamp(i * 250);
            if (step.HasValue) Assert.IsTrue(step.Value.CpuDuty >= 65 && step.Value.GpuDuty >= 65);
        }
        curve.EvaluateForControl(60, 50, 5300, null, null, FanSchedulerSettings.Default);
        Assert.IsTrue(curve.IsRamping);
        curve.Reset();
        Assert.IsNull(curve.ContinueRamp(5500));
        curve.EvaluateForControl(92, 50, 5600, null, null, FanSchedulerSettings.Default);
        Assert.IsNull(curve.ContinueRamp(5850));
    }

    [TestMethod]
    public void HighTemperatureOverridesTheRampAndRecoveryStartsFromFullSpeed()
    {
        var curve = new ContinuousFanCurve();
        (int, int) Sample(int cpu, int gpu, long ms) =>
            curve.EvaluateForControl(cpu, gpu, ms, null, null, FanSchedulerSettings.Default);
        curve.StartFrom(10, 20, 1000);
        Assert.AreEqual((65, 20), Sample(85, 55, 1000));
        Assert.AreEqual((65, 65), Sample(85, 85, 1000));
        Assert.AreEqual((100, 100), Sample(92, 60, 1000));
        Assert.AreEqual((99, 99), Sample(74, 64, 2000));
        Assert.AreEqual((100, 100), Sample(72, 88, 2000));
        Assert.AreEqual((100, 100), Sample(70, 62, 2250));
    }
}
