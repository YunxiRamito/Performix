using PreySense.Core.Configuration;
using static PreySense.Frontend.Services.StartupTaskService;

namespace PreySense.Tests;

[TestClass]
public class InstallationProfileTests
{
    private static readonly string AppDirectory = Path.Combine("fixture", "app");
    private static readonly string Marker = Path.Combine(AppDirectory, "Performix.pilot");
    private static readonly string PilotDirectory = Path.Combine(AppDirectory, "PilotData");
    private static readonly string PilotConfig = Path.Combine(PilotDirectory, ConfigurationService.ConfigFileName);

    [TestMethod]
    public void UnmarkedBuild_IgnoresPilotDataAndUnrelatedMarkers()
    {
        var files = new HashSet<string> { "Performix.pilot", PilotConfig };
        var profile = new InstallationProfile(AppDirectory, files.Contains);
        Assert.IsFalse(profile.IsPilot);
        Assert.IsFalse(profile.IsFirstPilotRun);
        Assert.IsNull(profile.PilotDataDirectory);
    }

    [TestMethod]
    public void Pilot_UsesOnlyItsOwnConfigAndKeepsTheLaunchSnapshot()
    {
        var files = new HashSet<string> { Marker, Path.Combine(AppDirectory, ConfigurationService.ConfigFileName) };
        var first = new InstallationProfile(AppDirectory, files.Contains);
        Assert.IsTrue(first.IsPilot);
        Assert.IsTrue(first.IsFirstPilotRun);
        Assert.AreEqual(PilotDirectory, first.PilotDataDirectory);

        files.Add(PilotConfig);
        var next = new InstallationProfile(AppDirectory, files.Contains);
        files.Remove(Marker);
        Assert.IsTrue(first.IsFirstPilotRun);
        Assert.IsTrue(next.IsPilot);
        Assert.IsFalse(next.IsFirstPilotRun);
        Assert.AreEqual(PilotDirectory, next.PilotDataDirectory);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Pilot_CannotQueryRepairCreateOrDeleteTheInstalledTask(bool existingConfig)
    {
        var profile = new InstallationProfile(AppDirectory,
            path => path == Marker || (existingConfig && path == PilotConfig));
        int calls = 0;
        var registration = new StartupTaskRegistration(
            _ => { calls++; return new SchtasksResult(1, string.Empty); },
            () => { calls++; return null; }, () => { calls++; return null; },
            () => { calls++; return true; }, _ => calls++, profile);

        Assert.IsFalse(registration.IsAvailable);
        Assert.IsFalse(registration.ResolveStartupPreference());
        Assert.IsFalse(registration.ReconcileExisting());
        Assert.IsFalse(registration.Reconcile(allowCreate: true));
        Assert.IsFalse(registration.IsEnabled());
        Assert.IsFalse(registration.SetEnabled(true));
        Assert.IsFalse(registration.SetEnabled(false));
        registration.RecordUserChoice(true);
        registration.RecordUserChoice(false);
        Assert.AreEqual(0, calls);
    }
}
