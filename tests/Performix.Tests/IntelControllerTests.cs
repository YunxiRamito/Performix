using Performix.Tests.MockSdk;
using Performix.XtuBridge;

namespace PreySense.Tests;

[TestClass]
public sealed class IntelControllerTests
{
    private const string Original = "v1,65,90,0,0,0,49,49,48,47,46,45,44,43";
    private const string Applied = "v1,115,115,-70,-70,-35,46,46,46,46,46,46,46,46";
    private static string[] Preset => ["--apply", "115", "115", "46", "-72", "-72", "-36"];

    [TestMethod]
    [DataRow("turbo", "XTU would disable Turbo Boost and require reboot.")]
    [DataRow("hidden", "Unexpected XTU staged control: 116")]
    [DataRow("mutated", "XTU changed another setting: 29")]
    [DataRow("stale", "Unexpected XTU staged control: 29")]
    public void Ratio44_RejectsHiddenAndInPlaceChangesBeforePreparing(string scenario, string reason)
    {
        var sdk = new TuningLibrary { Reboot = scenario == "turbo" };
        foreach (var control in sdk.Controls.Values.Where(c => c.Units == "x")) control.ActiveValue = 46;
        sdk.Controls[48].ActiveValue = sdk.Controls[47].ActiveValue = 115;
        sdk.Controls[34].ActiveValue = sdk.Controls[79].ActiveValue = -70;
        sdk.Controls[83].ActiveValue = -35;
        sdk.Controls.Add(26, new Control { Id = 26, ActiveValue = 1, Enabled = true, ReadOnly = true });
        sdk.Controls.Add(116, new Control { Id = 116, ActiveValue = 48, Enabled = true });
        sdk.OnPropose = s =>
        {
            switch (scenario)
            {
                case "turbo": s.Controls[26].Staged = 0; s.Controls[29].Enabled = false; break;
                case "hidden": s.Controls[116].Staged = 44; break;
                case "mutated": s.Controls[29].Enabled = false; break;
                case "stale": s.Controls[29].Staged = 49; break;
            }
        };
        var request = Preset;
        request[3] = "44";
        var controller = Controller(sdk, prepare: (_, _) => Assert.Fail("Unsafe preview was approved."));
        var error = Assert.Throws<InvalidOperationException>(() => controller.Run(request));
        Assert.AreEqual(reason, error.Message);
        Assert.AreEqual(1, sdk.Discards);
        Assert.AreEqual(0, sdk.Applies);
        Assert.AreEqual(46m, sdk.Controls[29].ActiveValue);
        Assert.AreEqual(1m, sdk.Controls[26].ActiveValue);
    }

    private static IntelController Controller(TuningLibrary sdk, Action<bool>? guard = null,
        Action<string, string>? prepare = null) =>
        new(sdk, typeof(ITuningLibrary), typeof(ClientTuningProposal), guard ?? (_ => { }), prepare ?? ((_, _) => { }));

    [TestMethod]
    public void Read_ReportsMissingLockedAndOutOfRangeControlsWithoutWriteAuthorization()
    {
        var sdk = new TuningLibrary { IsAutomatedProcessRunning = true };
        sdk.Controls[48].ActiveValue = 125;
        sdk.Controls[34].ReadOnly = true;
        sdk.Controls.Remove(79);
        sdk.Controls[83].RequiresReboot = true;
        var controller = Controller(sdk, _ => Assert.Fail(), (_, _) => Assert.Fail());
        Assert.AreEqual("v1,125,90,0,--,0,49,49,48,47,46,45,44,43|Core / Cache / GPU",
            controller.Run(["--read"]));
        Assert.AreEqual(0, sdk.Proposals);
        Assert.AreEqual(0, sdk.Applies);
    }

    [TestMethod]
    public void IdleReadConfirmsTurboAndDoesNotTouchProposalsOrApply()
    {
        var sdk = new TuningLibrary();
        var controller = Controller(sdk);
        Assert.ThrowsExactly<InvalidOperationException>(() => controller.Run(["--read-idle"]));
        sdk.Controls.Add(26, new Control { Id = 26, ActiveValue = 0, Enabled = true });
        Assert.ThrowsExactly<InvalidOperationException>(() => controller.Run(["--read-idle"]));
        sdk.Controls[26].ActiveValue = 1;
        sdk.Controls[26].Staged = 0;
        sdk.IsAutomatedProcessRunning = true;
        Assert.ThrowsExactly<InvalidOperationException>(() => controller.Run(["--read-idle"]));
        sdk.IsAutomatedProcessRunning = false;
        Assert.AreEqual(Original + "|", controller.Run(["--read-idle"]));
        Assert.AreEqual(0, sdk.Proposals + sdk.Applies + sdk.Discards);
        Assert.AreEqual(0m, sdk.Controls[26].Staged);
    }

    [TestMethod]
    public void Apply_RecordsRoundedSupportedValuesBeforeWritingAndChecksReadback()
    {
        var sdk = new TuningLibrary();
        var guards = new List<bool>();
        var records = new List<(string, string)>();
        var controller = Controller(sdk, guards.Add, (before, target) =>
        {
            Assert.AreEqual(0, sdk.Applies);
            records.Add((before, target));
        });
        Assert.AreEqual(Applied, controller.Run(Preset));
        Assert.AreEqual((Original, Applied), records.Single());
        CollectionAssert.AreEqual(new[] { true, true }, guards);
        Assert.AreEqual(2, sdk.Reads);
        Assert.AreEqual(1, sdk.Applies);
        Assert.AreEqual(Applied + "|", controller.Run(["--read"]));
        Assert.AreEqual(Original + "|", controller.Run(["--restore", Original, Applied]));
        CollectionAssert.AreEqual(new[] { true, true, false, false }, guards);
        Assert.AreEqual(2, sdk.Applies);
    }

    [TestMethod]
    [DataRow("denied", 0)]
    [DataRow("revoked", 1)]
    [DataRow("busy", 0)]
    [DataRow("becameBusy", 1)]
    [DataRow("locked", 0)]
    [DataRow("disabled", 0)]
    [DataRow("missing", 0)]
    [DataRow("unsupported", 0)]
    [DataRow("requiresReboot", 0)]
    [DataRow("additionalDelta", 1)]
    [DataRow("proposalReboot", 1)]
    [DataRow("journalFailure", 1)]
    public void UnsafeApply_NeverCommitsAndDiscardsAnyProposal(string scenario, int proposals)
    {
        var sdk = new TuningLibrary();
        switch (scenario)
        {
            case "busy": sdk.IsAutomatedProcessRunning = true; break;
            case "locked": sdk.Controls[34].ReadOnly = true; break;
            case "disabled": sdk.Controls[79].Enabled = false; break;
            case "missing": sdk.Controls.Remove(83); break;
            case "unsupported": sdk.Controls[34].SupportedValues.Remove(-70); break;
            case "requiresReboot": sdk.Controls[34].RequiresReboot = true; break;
            case "additionalDelta": sdk.ExtraChange = true; break;
            case "proposalReboot": sdk.Reboot = true; break;
        }
        var controller = Controller(sdk, _ =>
        {
            if (scenario == "denied" || (scenario == "revoked" && sdk.Proposals != 0))
                throw new InvalidOperationException("No authorization");
        }, (_, _) =>
        {
            if (scenario == "journalFailure") throw new InvalidOperationException("Cannot prepare");
            if (scenario == "becameBusy") sdk.IsAutomatedProcessRunning = true;
        });
        Assert.Throws<InvalidOperationException>(() => controller.Run(Preset));
        Assert.AreEqual(proposals, sdk.Proposals);
        Assert.AreEqual(proposals, sdk.Discards);
        Assert.AreEqual(0, sdk.Applies);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void PartialFailureOrMismatchedReadback_RestoresBaseline(bool fail)
    {
        var sdk = new TuningLibrary { FailFirstApply = fail, MismatchFirstApply = !fail };
        var controller = Controller(sdk);
        var error = Assert.Throws<InvalidOperationException>(() => controller.Run(Preset));
        StringAssert.Contains(error.Message, "Restored previous values");
        Assert.AreEqual(2, sdk.Applies);
        Assert.AreEqual(Original + "|", controller.Run(["--read"]));
    }

    [TestMethod]
    public void ExternalEditDuringApply_IsPreservedAndRollbackReportedUnverified()
    {
        var sdk = new TuningLibrary();
        sdk.OnRead = s => { if (s.Reads == 2) s.Controls[34].ActiveValue = -50; };
        var controller = Controller(sdk);
        var error = Assert.Throws<InvalidOperationException>(() => controller.Run(Preset));
        StringAssert.Contains(error.Message, "rollback is unverified");
        Assert.AreEqual("v1,65,90,-50,0,0,49,49,48,47,46,45,44,43|", controller.Run(["--read"]));
    }

    [TestMethod]
    public void LostResponse_RecoversBothPendingAndVerifiedFieldsButPreservesThirdPartyEdits()
    {
        var sdk = new TuningLibrary();
        const string last = "v1,85,100,-40,-40,-20,45,45,45,45,45,45,45,45";
        sdk.Controls[48].ActiveValue = 85;
        sdk.Controls[47].ActiveValue = 115;
        sdk.Controls[34].ActiveValue = -70;
        sdk.Controls[79].ActiveValue = -40;
        sdk.Controls[83].ActiveValue = -15;
        var controller = Controller(sdk);
        string[] restore = ["--restore", Original, last, Applied];
        const string expected = "v1,65,90,0,0,-15,49,49,48,47,46,45,44,43|GPU";
        Assert.AreEqual(expected, controller.Run(restore));
        Assert.AreEqual(expected, controller.Run(restore));
        Assert.AreEqual(1, sdk.Applies);
    }

    [TestMethod]
    public void PartialRestore_CanRetryWithoutReapplyingHighPower()
    {
        var sdk = new TuningLibrary { FailFirstApply = true };
        sdk.Controls[48].ActiveValue = 115;
        sdk.Controls[47].ActiveValue = 115;
        var controller = Controller(sdk);
        string[] restore = ["--restore", Original, Applied];
        Assert.Throws<InvalidOperationException>(() => controller.Run(restore));
        Assert.AreEqual(65m, sdk.Controls[48].ActiveValue);
        Assert.AreEqual(115m, sdk.Controls[47].ActiveValue);
        Assert.AreEqual(1, sdk.Applies);
        Assert.AreEqual(Original + "|", controller.Run(restore));
        Assert.AreEqual(2, sdk.Applies);
    }

    [TestMethod]
    [DataRow("--apply 14 90 46 -72 -72 -36")]
    [DataRow("--apply 115 100 46 -72 -72 -36")]
    [DataRow("--apply 115 116 46 -72 -72 -36")]
    [DataRow("--apply 115 115 47 -72 -72 -36")]
    [DataRow("--apply 115 115 46 -82 -72 -36")]
    [DataRow("--apply 115 115 46 -72 1 -36")]
    [DataRow("--restore " + Original + " v1,65,90,0,0,0,49,48,49,47,46,45,44,43")]
    [DataRow("--restore " + Original + " " + Applied + " v1,65,90,0,0,0")]
    public void BadArguments_AreRejectedBeforeAccess(string args)
    {
        var sdk = new TuningLibrary();
        Assert.Throws<InvalidOperationException>(() => Controller(sdk).Run(args.Split(' ')));
        Assert.AreEqual(0, sdk.Reads);
        Assert.AreEqual(0, sdk.Applies);
    }
}
