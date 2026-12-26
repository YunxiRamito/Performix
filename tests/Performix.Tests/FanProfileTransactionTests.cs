using PreySense.Core.Configuration;
using PreySense.Mode;

namespace PreySense.Tests;

[TestClass]
public sealed class FanProfileTransactionTests
{
    private string _folder = null!;
    private ConfigurationService _store = null!;

    [TestInitialize]
    public void SetUp()
    {
        _folder = Directory.CreateTempSubdirectory("Performix-FanProfile-").FullName;
        _store = new ConfigurationService(Path.Combine(_folder, ConfigurationService.ConfigFileName));
        _store.Update(c =>
        {
            c.Fans.Balanced.ControlMode = (int)FanControlMode.Auto;
            c.Fans.Balanced.CurveCpuTemps = null;
            c.Fans.ForegroundBindings = [new ForegroundFanBinding { Process = "before.exe", Mode = 1 }];
        });
    }

    [TestCleanup]
    public void CleanUp() => Directory.Delete(_folder, recursive: true);

    private static FanCurveProfile Curve() => new() { ControlMode = FanControlMode.Curve };

    [TestMethod]
    public async Task FailedApply_RestoresExactModeAndBindingsButKeepsUnrelatedEdits()
    {
        int invalidations = 0;
        try
        {
            await FanCurveStorage.SaveAndApplyAsync(_store, 1, Curve(),
                new Dictionary<string, byte> { ["after.exe"] = 1 }, () => invalidations++, () =>
                {
                    var during = _store.GetCurrent();
                    Assert.AreEqual((int)FanControlMode.Curve, during.Fans.Balanced.ControlMode);
                    Assert.AreEqual("after.exe", during.Fans.ForegroundBindings.Single().Process);
                    _store.Update(c => c.Fans.Turbo.ControlMode = (int)FanControlMode.Max);
                    throw new IOException("mock device unavailable");
                });
            Assert.Fail("The hardware error must reach the caller.");
        }
        catch (IOException ex) { Assert.AreEqual("mock device unavailable", ex.Message); }

        var fans = _store.Reload().Fans;
        Assert.AreEqual((int)FanControlMode.Auto, fans.Balanced.ControlMode);
        Assert.IsNull(fans.Balanced.CurveCpuTemps);
        Assert.AreEqual("before.exe", fans.ForegroundBindings.Single().Process);
        Assert.AreEqual((int)FanControlMode.Max, fans.Turbo.ControlMode);
        Assert.AreEqual(2, invalidations);
    }

    [TestMethod]
    public async Task FailedApply_DoesNotOverwriteNewerEditToSameProfile()
    {
        try
        {
            await FanCurveStorage.SaveAndApplyAsync(_store, 1, Curve(), null,
                () => Assert.Fail("No binding change."), () =>
                {
                    _store.Update(c => c.Fans.Balanced.ControlMode = (int)FanControlMode.Max);
                    throw new IOException("offline");
                });
            Assert.Fail("Expected the apply error.");
        }
        catch (IOException ex) { Assert.AreEqual("offline", ex.Message); }
        Assert.AreEqual((int)FanControlMode.Max, _store.Reload().Fans.Balanced.ControlMode);
    }

    [TestMethod]
    public async Task AutoApply_OnlyChangesTheEditedProfile()
    {
        var draft = Curve();
        draft.Curve.HysteresisCelsius = 4;
        await FanCurveStorage.SaveAndApplyAsync(_store, 4, draft, null,
            () => Assert.Fail("Auto-apply must not persist binding drafts."), () => Task.CompletedTask);
        var fans = _store.Reload().Fans;
        Assert.AreEqual(4, fans.Performance.CurveHysteresisCelsius);
        Assert.AreEqual((int)FanControlMode.Curve, fans.Performance.ControlMode);
        Assert.AreEqual((int)FanControlMode.Auto, fans.Balanced.ControlMode);
        Assert.AreEqual("before.exe", fans.ForegroundBindings.Single().Process);
    }
}
