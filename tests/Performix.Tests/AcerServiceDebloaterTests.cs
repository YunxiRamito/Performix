using System.ServiceProcess;
using System.Text.Json;
using PreySense.Core.Configuration;
using static PreySense.Core.Services.AcerServiceDebloater;
using static System.ServiceProcess.ServiceStartMode;

namespace PreySense.Tests;

// All batches use in-memory services and configuration. Nothing contacts the SCM,
// writes user preferences or launches a process, including on an elevated test run.
[TestClass]
public sealed class AcerServiceDebloaterTests
{
    private sealed class Fake(params State[] states) : IServiceBackend
    {
        public Dictionary<string, State> Services { get; } =
            states.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        public State[] Pending { get; set; } = [];
        public List<string> Mutations { get; } = [];
        public string? DenyStop, DenyStart, IgnoreMode;
        public ServiceBatch Batch => new(this, () => Pending, snapshots => Pending = snapshots);
        public IReadOnlyList<string> Installed() => Services.Keys.ToArray();
        public State Read(string name) => Services[name];

        private void Record(string operation, string name)
        {
            if (!Pending.Any(s => s.Name == name))
                throw new AssertFailedException($"No durable restore point before {operation} {name}");
            Mutations.Add($"{operation} {name}");
        }

        public void Stop(string name)
        {
            Record("stop", name);
            if (name == DenyStop) throw new InvalidOperationException("dependent service is running");
            Services[name] = Read(name) with { Running = false };
        }

        public void Start(string name)
        {
            Record("start", name);
            if (name == DenyStart) throw new InvalidOperationException("start timed out");
            Services[name] = Read(name) with { Running = true };
        }

        public void ChangeMode(string name, ServiceStartMode mode)
        {
            Record(mode.ToString(), name);
            if (name != IgnoreMode) Services[name] = Read(name) with { Mode = mode };
        }
    }

    [TestMethod]
    public void OnlyExplicitlyConfirmedInstalledAllowlistedServicesCanChange()
    {
        var fake = new Fake(new("PSSvc", Automatic, true), new("AcerUnknown", Manual, true),
            new("PredatorMonitor", Automatic, true), new("AASSvc", Manual, true),
            new("ASMSvc", Disabled, false), new("AcerServiceSvc", Automatic, true));
        fake.Batch.Disable(["pssvc", "AcerUnknown", "PredatorMonitor", "aassvc", "ASMSvc", "AcerCCAgentSvis"]);
        CollectionAssert.AreEqual(new[] { "stop AASSvc", "Disabled AASSvc" }, fake.Mutations);
        Assert.AreEqual(new State("AASSvc", Manual, true), fake.Pending.Single());
        Assert.IsFalse(IsManagedService(null));
        Assert.IsFalse(IsManagedService("PSSVC"));
        Assert.IsFalse(IsManagedService("AcerLightingService2"));
    }

    [TestMethod]
    public void EmptyConfirmationDoesNotFallBackToEveryService()
    {
        var fake = new Fake(new State("AASSvc", Automatic, true));
        Assert.ThrowsExactly<InvalidOperationException>(() => fake.Batch.Disable([]));
        Assert.IsEmpty(fake.Mutations);
        Assert.IsEmpty(fake.Pending);
    }

    [TestMethod]
    public void RestoreUsesExactPriorStartupModesAndRunningStateAfterRestart()
    {
        var fake = new Fake(new("AASSvc", Manual, true), new("ASMSvc", Automatic, false),
            new("AcerServiceSvc", Disabled, false));
        fake.Batch.Disable(null);
        var config = new PreySenseConfig();
        SaveRestore(config, fake.Pending);
        Assert.IsTrue(config.General.AcerServicesDebloated);
        var restored = JsonSerializer.Deserialize<PreySenseConfig>(JsonSerializer.Serialize(config))!;
        fake.Pending = ReadRestore(restored);
        fake.Mutations.Clear();
        fake.Batch.Restore();
        SaveRestore(restored, fake.Pending);
        CollectionAssert.AreEqual(new[] { "Automatic ASMSvc", "Manual AASSvc", "start AASSvc" }, fake.Mutations);
        Assert.IsEmpty(ReadRestore(restored));
        Assert.IsFalse(restored.General.AcerServicesDebloated);
    }

    [TestMethod]
    public void LegacyBooleanCannotAuthorizeAServiceStartOrInventAnOriginalStartupMode()
    {
        var config = new PreySenseConfig();
        config.General.AcerServicesDebloated = true;
        var fake = new Fake(new State("AASSvc", Disabled, false)) { Pending = ReadRestore(config) };
        Assert.ThrowsExactly<InvalidOperationException>(fake.Batch.Restore);
        Assert.ThrowsExactly<InvalidOperationException>(() => fake.Batch.Disable(null));
        Assert.IsEmpty(fake.Mutations);
    }

    [TestMethod]
    public void UntrustedOrDuplicateRestoreTargetsAreRejectedBeforeAnyOperation()
    {
        foreach (var invalid in new State[] { new("PSSvc", Automatic, true),
            new("AcerOther", Manual, false), new("aassvc", Manual, true), new("ASMSvc", Boot, false) })
        {
            var fake = new Fake(new State("AASSvc", Disabled, false))
            {
                Pending = [new("AASSvc", Manual, false), invalid]
            };
            Assert.ThrowsExactly<InvalidDataException>(fake.Batch.Restore);
            Assert.IsEmpty(fake.Mutations);
        }
    }

    [TestMethod]
    public void CannotPersistOriginalStateMeansNoWrites()
    {
        var fake = new Fake(new State("AASSvc", Automatic, true));
        var batch = new ServiceBatch(fake, () => [], _ => throw new IOException("disk full"));
        var ex = Assert.ThrowsExactly<InvalidOperationException>(() => batch.Disable(null));
        StringAssert.Contains(ex.Message, "disk full");
        Assert.IsEmpty(fake.Mutations);
    }

    [TestMethod]
    public void DependencyPreventsDisableAndEarlierServicesAreRolledBack()
    {
        var fake = new Fake(new("ASMSvc", Manual, true), new("AASSvc", Automatic, true)) { DenyStop = "AASSvc" };
        var ex = Assert.ThrowsExactly<InvalidOperationException>(() => fake.Batch.Disable(null));
        StringAssert.Contains(ex.Message, "dependent service");
        Assert.IsFalse(fake.Mutations.Contains("Disabled AASSvc"));
        Assert.AreEqual(new State("ASMSvc", Manual, true), fake.Read("ASMSvc"));
        Assert.IsEmpty(fake.Pending);
    }

    [TestMethod]
    public void FailedModeRestoreDoesNotAttemptStartOrOverwriteAnExternalChange()
    {
        var fake = new Fake(new State("AASSvc", Disabled, false), new State("ASMSvc", Manual, false))
        {
            Pending = [new("AASSvc", Manual, true), new("ASMSvc", Automatic, true)],
            IgnoreMode = "AASSvc"
        };
        var ex = Assert.ThrowsExactly<InvalidOperationException>(fake.Batch.Restore);
        StringAssert.Contains(ex.Message, "AASSvc");
        StringAssert.Contains(ex.Message, "ASMSvc");
        CollectionAssert.AreEqual(new[] { "Manual AASSvc" }, fake.Mutations);
        Assert.HasCount(2, fake.Pending);
    }

    [TestMethod]
    public void SilentStartupFailureIsDetectedAndFailedRollbackCanBeRetried()
    {
        var fake = new Fake(new("ASMSvc", Manual, true), new("AASSvc", Automatic, true))
        {
            IgnoreMode = "AASSvc", DenyStart = "AASSvc"
        };
        var ex = Assert.ThrowsExactly<InvalidOperationException>(() => fake.Batch.Disable(null));
        StringAssert.Contains(ex.Message, "Restore pending");
        Assert.AreEqual(new State("AASSvc", Automatic, true), fake.Pending.Single());
        Assert.AreEqual(new State("ASMSvc", Manual, true), fake.Read("ASMSvc"));
        Assert.ThrowsExactly<InvalidOperationException>(() => fake.Batch.Disable(null));
        fake.DenyStart = null;
        fake.Mutations.Clear();
        fake.Batch.Restore();
        CollectionAssert.AreEqual(new[] { "start AASSvc" }, fake.Mutations);
        Assert.IsEmpty(fake.Pending);
    }
}
