using System.Diagnostics;
using PreySense.Core.Diagnostics;

namespace PreySense.Tests;

[TestClass]
public sealed class CompilePriorityTests
{
    private sealed class Worker(int id) : ICompileWorker
    {
        public int Id { get; } = id;
        public bool Exited { get; set; }
        public bool Background { get; set; } = true;
        public bool Refuse { get; set; }
        public ProcessPriorityClass? Priority { get; set; } = ProcessPriorityClass.Normal;
        public List<ProcessPriorityClass> Writes { get; } = [];
        public bool Disposed { get; private set; }
        public bool SetPriority(ProcessPriorityClass value)
        {
            Assert.IsFalse(Disposed || Exited);
            if (Refuse) return false;
            Writes.Add(value);
            Priority = value;
            return true;
        }
        public void Dispose() => Disposed = true;
    }

    [TestMethod]
    public void AllowList_AcceptsOnlyToolchainExecutablesInCurrentUserSession()
    {
        static bool Eligible(string path, CompileToolchain toolchain = CompileToolchain.Rust, uint session = 1, bool same = true) =>
            CompilePriorityWorker.Eligible(toolchain, path, @"C:\Windows", 1, session, same);

        const string rustc = @"D:\.rustup\toolchains\stable\bin\rustc.exe";
        Assert.IsTrue(Eligible(rustc));
        Assert.IsTrue(Eligible(@"D:\LLVM\bin\clang++.exe", CompileToolchain.Cpp));
        Assert.IsTrue(Eligible(@"D:\VS\VC\Tools\MSVC\14.41\bin\Hostx64\x64\cl.exe", CompileToolchain.Cpp));
        Assert.IsTrue(Eligible(@"D:\mingw\libexec\gcc\x64\cc1plus.exe", CompileToolchain.Cpp));
        Assert.IsFalse(Eligible(rustc, CompileToolchain.Cpp));
        Assert.IsFalse(Eligible(rustc, session: 0));
        Assert.IsFalse(Eligible(rustc, session: 2));
        Assert.IsFalse(Eligible(rustc, same: false));
        Assert.IsFalse(Eligible(@"C:\Windows\bin\rustc.exe"));
        Assert.IsFalse(Eligible(@"C:\Temp\cl.exe", CompileToolchain.Cpp));
        Assert.IsFalse(Eligible(@"D:\.cargo\bin\cargo.exe"));
        Assert.IsFalse(Eligible(@"D:\bin\powershell.exe"));
        Assert.IsFalse(Eligible(@"D:\bin\rustc.exe.bat"));
        Assert.IsFalse(Eligible("rustc.exe"));
    }

    [TestMethod]
    public void OffByDefault_SkipsForegroundExitedOrCustomPriorities()
    {
        var lease = new CompilePriorityLease();
        lease.Tick(0, (_, _) => throw new AssertFailedException("Idle sessions cannot scan."));
        Assert.IsFalse(lease.Status.Running);
        lease.Start(CompileToolchain.Rust, 0);
        Worker[] ignored = [
            new(1) { Background = false }, new(2) { Exited = true },
            new(3) { Priority = ProcessPriorityClass.AboveNormal },
            new(4) { Priority = ProcessPriorityClass.BelowNormal },
            new(5) { Priority = null }, new(6) { Refuse = true }
        ];
        lease.Tick(1, (_, _) => ignored);
        Assert.IsTrue(ignored.All(w => w.Disposed && w.Writes.Count == 0));
        Assert.AreEqual(0, lease.Status.Adjusted);
        Assert.IsTrue(lease.Status.ScanFailed);
    }

    [TestMethod]
    public void Expiry_RestoresEvenAfterScanFailure_AndCannotBeExtendedByRestart()
    {
        var lease = new CompilePriorityLease();
        var w = new Worker(1);
        lease.Start(CompileToolchain.Rust, 100);
        lease.Tick(101, (_, _) => [w]);
        lease.Tick(200, (_, _) => throw new InvalidOperationException());
        Assert.IsTrue(lease.Status.ScanFailed);
        lease.Start(CompileToolchain.Cpp, 599_000);
        Assert.AreEqual(CompileToolchain.Rust, lease.Status.Toolchain);
        lease.Tick(600_100, (_, _) => throw new AssertFailedException("Expired sessions cannot scan."));
        Assert.IsFalse(lease.Status.Running);
        Assert.AreEqual(1, lease.Status.Restored);
        Assert.IsTrue(w.Disposed);
        CollectionAssert.AreEqual(new[] { ProcessPriorityClass.BelowNormal, ProcessPriorityClass.Normal }, w.Writes);
    }

    [TestMethod]
    public void Stop_DoesNotTouchExitedOrExternallyAdjustedWorkers_RetriesFailedRestores()
    {
        var lease = new CompilePriorityLease();
        var exited = new Worker(1);
        var changed = new Worker(2);
        var blocked = new Worker(3);
        lease.Start(CompileToolchain.Cpp, 0);
        lease.Tick(2, (_, _) => [exited, changed, blocked]);
        exited.Exited = true;
        changed.Priority = ProcessPriorityClass.High;
        blocked.Refuse = true;
        lease.Stop();
        Assert.AreEqual(1, lease.Status.PendingRestore);
        Assert.AreEqual(0, lease.Status.Restored);
        Assert.HasCount(1, exited.Writes);
        Assert.HasCount(1, changed.Writes);
        Assert.AreEqual(ProcessPriorityClass.High, changed.Priority);
        Assert.IsFalse(blocked.Disposed);
        blocked.Refuse = false;
        lease.Tick(3, (_, _) => []);
        Assert.AreEqual(0, lease.Status.PendingRestore);
        Assert.AreEqual(1, lease.Status.Restored);
        Assert.IsTrue(blocked.Disposed);
    }

    [TestMethod]
    public void BecomingForegroundRestoresPriority_AndReusedPidNeverInheritsOldObligation()
    {
        var lease = new CompilePriorityLease();
        var first = new Worker(11);
        var replacement = new Worker(11) { Priority = ProcessPriorityClass.AboveNormal };
        lease.Start(CompileToolchain.Cpp, 0);
        lease.Tick(1, (_, _) => [first]);
        first.Background = false;
        lease.Tick(2, (_, _) => []);
        Assert.AreEqual(ProcessPriorityClass.Normal, first.Priority);
        Assert.AreEqual(0, lease.Status.ActiveWorkers);
        first.Exited = true;
        lease.Tick(3, (_, known) => known.ContainsKey(11) ? [] : [replacement]);
        lease.Stop();
        Assert.IsEmpty(replacement.Writes);
        Assert.IsTrue(first.Disposed && replacement.Disposed);
    }
}
