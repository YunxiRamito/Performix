using System.Diagnostics;

namespace PreySense.Core.Diagnostics;

public enum CompileToolchain { Rust, Cpp }

public sealed record CompilePriorityStatus(
    CompileToolchain Toolchain, bool Running, int RemainingSeconds, int ActiveWorkers,
    int Adjusted, int Restored, bool ScanFailed, int PendingRestore);

/// <summary>One opt-in, process-local session. No policy is persisted across launches.</summary>
public static class CompilePrioritySession
{
    private static readonly object Gate = new();
    private static readonly CompilePriorityLease Lease = new();
    private static readonly Timer Timer = new(_ => Poll(), null, Timeout.Infinite, Timeout.Infinite);
    private static volatile CompilePriorityStatus _status = Lease.Status;
    private static bool _closing;

    public static CompilePriorityStatus Status => _status;

    public static void Start(CompileToolchain toolchain)
    {
        lock (Gate)
        {
            if (_closing || Lease.Status.Running || Lease.Status.PendingRestore != 0) return;
            Lease.Start(toolchain, Environment.TickCount64);
            _status = Lease.Status;
            if (_status.Running) Timer.Change(0, Timeout.Infinite);
        }
    }

    public static void Stop()
    {
        lock (Gate)
        {
            Lease.Stop();
            Schedule();
        }
    }

    public static void Shutdown()
    {
        lock (Gate)
        {
            _closing = true;
            Timer.Change(Timeout.Infinite, Timeout.Infinite);
            Lease.Stop();
            _status = Lease.Status;
        }
    }

    private static void Poll()
    {
        lock (Gate)
        {
            if (_closing) return;
            Lease.Tick(Environment.TickCount64, CompilePriorityWorker.Find);
            Schedule();
        }
    }

    private static void Schedule()
    {
        _status = Lease.Status;
        int delay = _status.Running || _status.PendingRestore > 0 ? 2000 : Timeout.Infinite;
        if (!_closing) Timer.Change(delay, Timeout.Infinite);
    }
}

internal interface ICompileWorker : IDisposable
{
    int Id { get; }
    bool Exited { get; }
    bool Background { get; }
    ProcessPriorityClass? Priority { get; }
    bool SetPriority(ProcessPriorityClass value);
}

/// <summary>
/// Owns handles rather than reopening a PID when restoring. A manual priority change
/// relinquishes ownership for the rest of this worker's lifetime.
/// </summary>
internal sealed class CompilePriorityLease
{
    private const int DurationMs = 10 * 60 * 1000;
    private readonly Dictionary<int, ICompileWorker> _workers = new();
    private readonly HashSet<int> _released = new();
    private long _deadline;
    public CompilePriorityStatus Status { get; private set; } = new(default, false, 0, 0, 0, 0, false, 0);

    public void Start(CompileToolchain toolchain, long now)
    {
        if (Status.Running || _workers.Count != 0 || !Enum.IsDefined(toolchain)) return;
        _deadline = now + DurationMs;
        Status = new(toolchain, true, DurationMs / 1000, 0, 0, 0, false, 0);
    }

    public void Tick(long now, Func<CompileToolchain, IReadOnlyDictionary<int, ICompileWorker>, IEnumerable<ICompileWorker>> scan)
    {
        if (!Status.Running || now >= _deadline)
        {
            Stop();
            return;
        }
        RefreshExisting(stopping: false);
        var failed = false;
        try
        {
            foreach (var worker in scan(Status.Toolchain, _workers))
            {
                if (_workers.ContainsKey(worker.Id) || worker.Exited || !worker.Background ||
                    worker.Priority != ProcessPriorityClass.Normal)
                {
                    worker.Dispose();
                    continue;
                }
                if (!worker.SetPriority(ProcessPriorityClass.BelowNormal))
                {
                    if (!worker.Exited) failed = true;
                    worker.Dispose();
                    continue;
                }
                _workers.Add(worker.Id, worker);
                Status = Status with { Adjusted = Status.Adjusted + 1 };
            }
        }
        catch (Exception)
        {
            // A failed enumeration must never abandon the handles we already own.
            failed = true;
        }
        Status = Status with
        {
            ActiveWorkers = _workers.Count - _released.Count,
            RemainingSeconds = (int)((_deadline - now + 999) / 1000),
            ScanFailed = failed
        };
    }

    public void Stop()
    {
        RefreshExisting(stopping: true);
        Status = Status with { Running = false, RemainingSeconds = 0, ActiveWorkers = 0, PendingRestore = _workers.Count };
    }

    private void RefreshExisting(bool stopping)
    {
        foreach (var (id, worker) in _workers.ToArray())
        {
            if (!worker.Exited && !_released.Contains(id))
            {
                var priority = worker.Priority;
                if (priority is null) continue; // retain the handle and retry
                if (priority == ProcessPriorityClass.BelowNormal)
                {
                    if (!stopping && worker.Background) continue;
                    if (!worker.SetPriority(ProcessPriorityClass.Normal)) continue;
                    Status = Status with { Restored = Status.Restored + 1 };
                }
                if (!stopping)
                {
                    _released.Add(id);
                    continue;
                }
            }
            if (!stopping && !worker.Exited) continue;
            _released.Remove(id);
            _workers.Remove(id);
            worker.Dispose();
        }
    }
}
