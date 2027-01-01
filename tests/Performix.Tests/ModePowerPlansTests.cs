using PreySense.Mode;

namespace PreySense.Tests;

// Synthetic copies and a fake activation backend keep every test independent of the host plan.
[TestClass]
public sealed class ModePowerPlansTests
{
    private static readonly Guid Saver = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    private static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid High = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static readonly Guid Ultimate = new("e9a42b02-d5df-448d-aa00-03f14749eb61");
    private static readonly Guid LowMinimum = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid FullMinimum = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid SaverCopy = new("33333333-3333-3333-3333-333333333333");

    private sealed class Plans : ModePowerPlans.IPlans
    {
        public Guid? Current = LowMinimum;
        public int Reads;
        public List<Guid> Visible = [LowMinimum, Balanced, FullMinimum, SaverCopy];
        public List<Guid> Activations { get; } = [];
        public List<Guid> PowerCfgActivations { get; } = [];
        public Func<Guid, bool>? OnPowerCfg;
        public Dictionary<Guid, string> Names { get; } = new()
        {
            [Saver] = "节能", [SaverCopy] = "节能", [Balanced] = "平衡", [High] = "高性能",
            [Ultimate] = "卓越性能", [LowMinimum] = "卓越性能", [FullMinimum] = "卓越性能"
        };
        public Dictionary<Guid, (uint, uint)> Ac { get; } = new()
        {
            [Saver] = (5, 100), [SaverCopy] = (5, 100), [Balanced] = (5, 99), [High] = (5, 100),
            [LowMinimum] = (5, 100), [FullMinimum] = (100, 100)
        };
        public Action? OnEnumerate;
        public Func<Guid, bool>? OnActivate;

        public Guid? Active() { Reads++; return Current; }
        public IReadOnlyList<Guid> Enumerate()
        {
            Reads++;
            OnEnumerate?.Invoke();
            return Visible;
        }
        public string? Name(Guid id) { Reads++; return Names.GetValueOrDefault(id); }
        public (uint Min, uint Max)? AcRange(Guid id)
        {
            Reads++;
            return Ac.TryGetValue(id, out var pair) ? pair : null;
        }
        public bool Activate(Guid id)
        {
            Activations.Add(id);
            if (OnActivate is not null) return OnActivate(id);
            Current = id;
            return true;
        }
        public bool ActivateViaPowerCfg(Guid id, out string error)
        {
            PowerCfgActivations.Add(id);
            error = "system denied the change";
            return OnPowerCfg?.Invoke(id) ?? false;
        }
    }

    [TestMethod]
    public void ResolveAllFiveModesWithoutChangingTheActiveScheme()
    {
        var plans = new Plans();
        foreach (var (mode, expected, label) in new (byte, Guid, string)[]
        {
            (6, SaverCopy, "Power saver"), (0, Balanced, "Windows balanced"),
            (1, High, "High performance"), (4, FullMinimum, "Ultimate performance"),
            (5, FullMinimum, "Ultimate performance")
        })
        {
            Assert.AreEqual(label, ModePowerPlans.LabelKey(mode));
            Assert.IsTrue(ModePowerPlans.TryResolve(mode, plans, out var id, out var error), error);
            Assert.AreEqual(expected, id);
        }
        Assert.IsEmpty(plans.Activations);
        Assert.AreEqual(LowMinimum, plans.Current);
    }

    [TestMethod]
    public void UltimateRequiresTwoReadableHundredPercentAcIndicesAndAnExactName()
    {
        var plans = new Plans();
        plans.Ac[FullMinimum] = (100, 99);
        Assert.IsFalse(ModePowerPlans.TryActivate(4, plans, out _, out var error));
        StringAssert.Contains(error, "100%");
        plans.Ac.Remove(FullMinimum);
        Assert.IsFalse(ModePowerPlans.TryActivate(5, plans, out _, out _));
        plans.Ac[FullMinimum] = (100, 100);
        plans.Names[FullMinimum] = "卓越性能 (custom)";
        Assert.IsFalse(ModePowerPlans.TryActivate(5, plans, out _, out _));
        Assert.IsEmpty(plans.Activations);
    }

    [TestMethod]
    public void TemplateLanguageAndAlreadyActiveMatchingCopyAreRespected()
    {
        var plans = new Plans { Current = FullMinimum };
        plans.Ac[LowMinimum] = (100, 100);
        plans.Names[Ultimate] = plans.Names[FullMinimum] = plans.Names[LowMinimum] = "Performances optimales";
        Assert.IsTrue(ModePowerPlans.TryActivate(5, plans, out var selected, out var error), error);
        Assert.AreEqual(FullMinimum, selected);
        Assert.IsEmpty(plans.Activations);
    }

    [TestMethod]
    public void BothActivationMethodsRequestOnlyTheSelectedHighPerformanceCopy()
    {
        var plans = new Plans { OnActivate = _ => false };
        plans.Names[LowMinimum] = "High performance";
        plans.Current = Balanced;
        Assert.IsFalse(ModePowerPlans.TryActivate(1, plans, out var selected, out var error));
        Assert.AreEqual(Guid.Empty, selected);
        StringAssert.Contains(error, LowMinimum.ToString());
        StringAssert.Contains(error, "system denied");
        CollectionAssert.AreEqual(new[] { LowMinimum }, plans.PowerCfgActivations);
        CollectionAssert.AreEqual(new[] { LowMinimum }, plans.Activations);
    }

    [TestMethod]
    public void PowerCfgFallbackRequiresSuccessfulReadbackOfTheExactPlan()
    {
        var plans = new Plans { OnActivate = _ => false };
        plans.OnPowerCfg = id => { plans.Current = id; return true; };
        Assert.IsTrue(ModePowerPlans.TryActivate(1, plans, out var id, out var error), error);
        Assert.AreEqual(High, id);
        plans.OnPowerCfg = _ => true;
        Assert.IsFalse(ModePowerPlans.TryActivate(0, plans, out _, out error));
        StringAssert.Contains(error, "did not confirm");
        CollectionAssert.AreEqual(new[] { High, Balanced }, plans.PowerCfgActivations);
    }

    [TestMethod]
    public void NativeFailureDoesNotTakeBackAnExternalPlanOrRetryAnIneligibleCopy()
    {
        var plans = new Plans();
        plans.OnActivate = _ => { plans.Current = Balanced; return false; };
        Assert.IsFalse(ModePowerPlans.TryActivate(4, plans, out _, out _));
        plans.OnActivate = id => { plans.Ac[id] = (5, 100); return false; };
        Assert.IsFalse(ModePowerPlans.TryActivate(4, plans, out _, out _));
        Assert.IsEmpty(plans.PowerCfgActivations);
        Assert.AreEqual(Balanced, plans.Current);
    }

    [TestMethod]
    public void OnlyHighPerformanceCanUseAHiddenReadableStandardGuid()
    {
        var plans = new Plans { Visible = [] };
        plans.Ac[Ultimate] = (100, 100);
        Assert.IsFalse(ModePowerPlans.TryActivate(0, plans, out _, out _));
        Assert.IsFalse(ModePowerPlans.TryActivate(6, plans, out _, out _));
        Assert.IsFalse(ModePowerPlans.TryActivate(5, plans, out _, out _));
        plans.Ac.Remove(High);
        Assert.IsFalse(ModePowerPlans.TryActivate(1, plans, out _, out _));
        Assert.IsEmpty(plans.Activations);
        plans.Ac[High] = (5, 100);
        Assert.IsTrue(ModePowerPlans.TryActivate(1, plans, out var selected, out var error), error);
        Assert.AreEqual(High, selected);
        CollectionAssert.AreEqual(new[] { High }, plans.Activations);
    }

    [TestMethod]
    public void NeverActivatesAnUnknownModeOrActsOnAnIncompleteScan()
    {
        var plans = new Plans();
        Assert.AreEqual(string.Empty, ModePowerPlans.LabelKey(255));
        Assert.IsFalse(ModePowerPlans.TryResolve(255, plans, out _, out _));
        Assert.IsFalse(ModePowerPlans.TryActivate(255, plans, out _, out _));
        Assert.AreEqual(0, plans.Reads);
        plans.OnEnumerate = () => throw new IOException("scan failed");
        Assert.IsFalse(ModePowerPlans.TryActivate(1, plans, out _, out var error));
        StringAssert.Contains(error, "scan failed");
        plans.Current = null;
        Assert.IsFalse(ModePowerPlans.TryActivate(0, plans, out _, out _));
        Assert.IsEmpty(plans.Activations);
    }

    [TestMethod]
    public void ExternalPlanChangesAreNotOverwrittenDuringDiscoveryOrVerification()
    {
        var plans = new Plans();
        plans.OnEnumerate = () => plans.Current = SaverCopy;
        Assert.IsFalse(ModePowerPlans.TryActivate(4, plans, out _, out _));
        Assert.IsEmpty(plans.Activations);
        plans.OnEnumerate = null;
        plans.OnActivate = _ => { plans.Current = Balanced; return true; };
        Assert.IsFalse(ModePowerPlans.TryActivate(4, plans, out _, out var error));
        StringAssert.Contains(error, "did not confirm");
        Assert.AreEqual(Balanced, plans.Current);
        CollectionAssert.AreEqual(new[] { FullMinimum }, plans.Activations);
    }

    [TestMethod]
    public void BothPerformanceModesShareOneActivationAndRequireValidReadback()
    {
        var plans = new Plans();
        Assert.IsTrue(ModePowerPlans.TryActivate(4, plans, out var first, out var error), error);
        Assert.IsTrue(ModePowerPlans.TryActivate(5, plans, out var second, out error), error);
        Assert.AreEqual(first, second);
        CollectionAssert.AreEqual(new[] { FullMinimum }, plans.Activations);
        plans.Current = Balanced;
        plans.OnActivate = id => { plans.Current = id; plans.Ac[id] = (5, 100); return true; };
        Assert.IsFalse(ModePowerPlans.TryActivate(4, plans, out _, out error));
        StringAssert.Contains(error, "processor settings");
        Assert.HasCount(2, plans.Activations);
    }
}
