using Predex.WinUI.Services;
using System.ComponentModel;

namespace PreySense.Tests;

/// <summary>
/// The Services page switch: one control, one destructive direction.
///
/// UX review item 2 asked for a confirmation before the batch stop. That decision lives in
/// ServicesToggleGuard (dependency-free, linked into this project) so these tests are the
/// evidence for it: the harmless direction stays one click, the destructive direction never
/// runs without an explicit "yes", and a binding echo can never re-trigger the action.
/// </summary>
[TestClass]
public class ServicesToggleGuardTests
{
    [TestMethod]
    public void CatalogueAlone_DoesNotCountAsInstalledOrActionable()
    {
        var scan = new OemServiceScan(Enumerable.Range(1, 14)
            .Select(i => new OemServiceEntry($"Acer{i}", $"Candidate {i}", OemServiceState.NotInstalled, Managed: true))
            .ToArray(), complete: true);

        Assert.IsTrue(scan.ConfirmedEmpty);
        Assert.AreEqual(14, scan.Missing.Count);
        Assert.AreEqual(0, scan.Visible.Count);
        Assert.AreEqual(0, scan.InstalledCount);
        Assert.AreEqual(0, scan.RunningCount);
        Assert.AreEqual(0, scan.PausePlan.Count);
    }

    [TestMethod]
    public void OnlyExplicitScmAbsence_IsClassifiedAsNotInstalled()
    {
        Assert.AreEqual(OemServiceState.NotInstalled, OemServiceEntry.ReadFailure(
            new InvalidOperationException("wrapped", new Win32Exception(1060))));
        Assert.AreEqual(OemServiceState.Unknown, OemServiceEntry.ReadFailure(
            new InvalidOperationException("wrapped", new Win32Exception(5))));
        Assert.AreEqual(OemServiceState.Unknown, OemServiceEntry.ReadFailure(new UnauthorizedAccessException()));
        Assert.AreEqual(OemServiceState.Unknown, OemServiceEntry.ReadFailure(new InvalidOperationException("1060")));
        Assert.IsFalse(new OemServiceScan([], complete: false).ConfirmedEmpty);
    }

    [TestMethod]
    public void Scan_SeparatesUnknownMissingAndReadOnlyFromTheConfirmedPlan()
    {
        var scan = new OemServiceScan([
            new("Inaccessible", "A", OemServiceState.Unknown, Managed: true),
            new("Missing", "B", OemServiceState.NotInstalled, Managed: true),
            new("VendorAgent", "C", OemServiceState.Running),
            new("Disabled", "D", OemServiceState.Disabled, Managed: true, StartupDisabled: true),
            new("DelayedStop", "E", OemServiceState.Running, Managed: true, StartupDisabled: true),
            new("AASSvc", "F", OemServiceState.NotRunning, Managed: true),
            new("ASMSvc", "G", OemServiceState.Running, Managed: true)
        ], complete: true);

        Assert.IsFalse(scan.ConfirmedEmpty);
        Assert.AreEqual(5, scan.InstalledCount);
        Assert.AreEqual(3, scan.RunningCount);
        Assert.AreEqual(1, scan.UnknownCount);
        Assert.AreEqual("Inaccessible", scan.Visible[^1].Name);
        Assert.AreEqual("Missing", scan.Missing.Single().Name);
        CollectionAssert.AreEqual(new[] { "AASSvc", "ASMSvc" }, scan.PausePlan.Select(item => item.Name).ToArray());
    }

    [TestMethod]
    public void SwitchingOff_RequiresConfirmation()
    {
        // Services currently enabled, user turns the switch off → stop + disable all.
        Assert.AreEqual(
            ServicesToggleAction.ConfirmThenApply,
            ServicesToggleGuard.Classify(newIsOn: false, currentIsEnabled: true, canManage: true));
    }

    [TestMethod]
    public void SwitchingOn_AppliesDirectly()
    {
        // Restoring the OEM services is the safe direction: no dialog in the way.
        Assert.AreEqual(
            ServicesToggleAction.ApplyDirectly,
            ServicesToggleGuard.Classify(newIsOn: true, currentIsEnabled: false, canManage: true));
    }

    [TestMethod]
    public void BindingEcho_IsIgnored()
    {
        // The OneWay IsOn push raises Toggled too; acting on it would loop.
        Assert.AreEqual(
            ServicesToggleAction.Ignore,
            ServicesToggleGuard.Classify(newIsOn: true, currentIsEnabled: true, canManage: true));
        Assert.AreEqual(
            ServicesToggleAction.Ignore,
            ServicesToggleGuard.Classify(newIsOn: false, currentIsEnabled: false, canManage: true));
    }

    [TestMethod]
    public void UnmanageableVendor_IsIgnored()
    {
        // Only Acer has a backend in this build; every other brand is read only.
        Assert.AreEqual(
            ServicesToggleAction.Ignore,
            ServicesToggleGuard.Classify(newIsOn: false, currentIsEnabled: true, canManage: false));
        Assert.AreEqual(
            ServicesToggleAction.Ignore,
            ServicesToggleGuard.Classify(newIsOn: true, currentIsEnabled: false, canManage: false));
    }

    [TestMethod]
    public void CancelOrUnshownDialog_BlocksTheStop()
    {
        Assert.IsTrue(ServicesToggleGuard.MayProceed(true), "a confirmed dialog must allow the stop");
        Assert.IsFalse(ServicesToggleGuard.MayProceed(false), "cancel must block the stop");
        Assert.IsFalse(ServicesToggleGuard.MayProceed(null),
            "a dialog that could not be shown must not be read as consent");
    }
}
