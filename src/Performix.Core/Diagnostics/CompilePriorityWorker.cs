using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PreySense.Core.Diagnostics;

/// <summary>Only native compiler workers. Never target shells, IDEs, build hosts or services.</summary>
internal sealed class CompilePriorityWorker(int id, SafeProcessHandle handle) : ICompileWorker
{
    private const uint QueryLimited = 0x1000, SetInformation = 0x0200, Synchronize = 0x100000;
    private const uint TokenQuery = 0x0008;

    public int Id { get; } = id;
    public bool Exited => WaitForSingleObject(handle, 0) == 0;
    public bool Background => GetWindowThreadProcessId(GetForegroundWindow(), out var pid) != 0 && pid != 0 && pid != Id;
    public ProcessPriorityClass? Priority
    {
        get
        {
            uint value = GetPriorityClass(handle);
            return value != 0 ? (ProcessPriorityClass)value : null;
        }
    }

    public bool SetPriority(ProcessPriorityClass value)
    {
        if (value == ProcessPriorityClass.BelowNormal)
        {
            if (!Background || Priority != ProcessPriorityClass.Normal) return false;
        }
        else if (value != ProcessPriorityClass.Normal || Priority != ProcessPriorityClass.BelowNormal) return false;
        return SetPriorityClass(handle, (uint)value);
    }

    public void Dispose() => handle.Dispose();

    internal static bool Matches(CompileToolchain toolchain, string name) => toolchain switch
    {
        CompileToolchain.Rust => name.Equals("rustc", StringComparison.OrdinalIgnoreCase),
        CompileToolchain.Cpp => name.ToLowerInvariant() is "cl" or "clang" or "clang++" or "clang-cl" or "cc1" or "cc1plus",
        _ => false
    };

    internal static bool Eligible(CompileToolchain toolchain, string image, string systemRoot,
        uint ownerSession, uint session, bool sameUser)
    {
        if (ownerSession == 0 || ownerSession != session || !sameUser ||
            !Path.IsPathFullyQualified(image) || string.IsNullOrWhiteSpace(systemRoot) ||
            image.StartsWith(systemRoot.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) ||
            !image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;

        string name = Path.GetFileNameWithoutExtension(image);
        if (!Matches(toolchain, name)) return false;
        // Prevent unrelated programs with short names (notably cl.exe) from matching.
        return name.ToLowerInvariant() switch
        {
            "cl" => image.Contains(@"\VC\Tools\MSVC\", StringComparison.OrdinalIgnoreCase),
            "cc1" or "cc1plus" => image.Contains(@"\gcc\", StringComparison.OrdinalIgnoreCase),
            _ => image.EndsWith(@"\bin\" + name + ".exe", StringComparison.OrdinalIgnoreCase)
        };
    }

    internal static IEnumerable<ICompileWorker> Find(CompileToolchain toolchain, IReadOnlyDictionary<int, ICompileWorker> known)
    {
        using var me = WindowsIdentity.GetCurrent();
        if (me.User is not { } user || !ProcessIdToSessionId(Environment.ProcessId, out uint session) || session == 0)
            throw new InvalidOperationException("Interactive account unavailable.");

        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                ICompileWorker? worker;
                try
                {
                    if (known.ContainsKey(process.Id) || !Matches(toolchain, process.ProcessName)) continue;
                    worker = TryOpen(process.Id, toolchain, user, session, windows);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
                    or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
                {
                    continue; // inaccessible or already exited
                }
                if (worker != null) yield return worker;
            }
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    private static CompilePriorityWorker? TryOpen(int pid, CompileToolchain toolchain,
        SecurityIdentifier user, uint session, string windows)
    {
        var process = OpenProcess(QueryLimited | SetInformation | Synchronize, false, pid);
        bool retain = false;
        try
        {
            if (process.IsInvalid || !ProcessIdToSessionId(pid, out uint targetSession) || session != targetSession)
                return null;
            int length = 1024;
            var path = new StringBuilder(length);
            if (!QueryFullProcessImageName(process, 0, path, ref length) ||
                !OpenProcessToken(process, TokenQuery, out var token)) return null;
            using (token)
            using (var owner = new WindowsIdentity(token.DangerousGetHandle()))
            {
                if (owner.User is not { } targetUser ||
                    !Eligible(toolchain, path.ToString(), windows, session, targetSession, user.Equals(targetUser))) return null;
            }
            var worker = new CompilePriorityWorker(pid, process);
            retain = true;
            return worker;
        }
        finally { if (!retain) process.Dispose(); }
    }

    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool ProcessIdToSessionId(int pid, out uint session);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(
        SafeProcessHandle process, uint flags, StringBuilder path, ref int size);
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(
        SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("kernel32.dll")] private static extern uint GetPriorityClass(SafeProcessHandle process);
    [DllImport("kernel32.dll")] private static extern bool SetPriorityClass(SafeProcessHandle process, uint priorityClass);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
}
