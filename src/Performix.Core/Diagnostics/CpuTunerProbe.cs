using System.Diagnostics;
using System.Management;
using System.ServiceProcess;

namespace PreySense.Core.Diagnostics;

/// <summary>Observed processes, scheduled startup and saved keys. No hardware readback is implied.</summary>
public sealed record CpuTunerStatus
{
    public bool ThrottleStopRunning { get; init; }
    public bool XtuServiceRunning { get; init; }
    public bool XtuRunning { get; init; }
    public bool TaskFound { get; init; }
    public bool? TaskEnabled { get; init; }
    public bool HasConfig { get; init; }
    public bool HasVoltageSettings { get; init; }
    public bool HasPowerSettings { get; init; }
}

public static class CpuTunerProbe
{
    private const int MaxIniBytes = 256 * 1024;

    public static bool IsInteractiveTunerRunning()
    {
        var processes = ReadProcesses(includePath: false);
        return processes.ThrottleStop || processes.Xtu;
    }

    /// <summary>Run off the UI thread. Each source can be unavailable independently.</summary>
    public static CpuTunerStatus Inspect()
    {
        var processes = ReadProcesses(includePath: true);
        var task = FindStartup();
        var status = new CpuTunerStatus
        {
            ThrottleStopRunning = processes.ThrottleStop,
            XtuRunning = processes.Xtu,
            XtuServiceRunning = IsXtuServiceRunning(),
            TaskFound = task.Path != null,
            TaskEnabled = task.Enabled
        };
        return ReadConfig(status, processes.Path ?? task.Path);
    }

    internal static bool IsXtuClient(string name) =>
        name.Equals("PerfTune", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("XtuUi", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("XtuUiLauncher", StringComparison.OrdinalIgnoreCase);

    private static (bool ThrottleStop, bool Xtu, string? Path) ReadProcesses(bool includePath)
    {
        bool ts = false, xtu = false;
        string? path = null;
        try
        {
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                try
                {
                    string name = process.ProcessName;
                    xtu |= IsXtuClient(name);
                    if (!name.Equals("ThrottleStop", StringComparison.OrdinalIgnoreCase)) continue;
                    ts = true;
                    if (includePath) path ??= process.MainModule?.FileName;
                }
                catch (Exception) { /* Process exited or runs elevated. */ }
            }
        }
        catch (Exception) { /* Process enumeration unavailable. */ }
        return (ts, xtu, path);
    }

    private static bool IsXtuServiceRunning()
    {
        try
        {
            using var service = new ServiceController("XTU3SERVICE");
            return service.Status == ServiceControllerStatus.Running;
        }
        catch (Exception) { return false; }
    }

    private static (string? Path, bool? Enabled) FindStartup()
    {
        (string? Path, bool? Enabled) best = default;
        var budget = TimeSpan.FromSeconds(3);
        var timer = Stopwatch.StartNew();
        try
        {
            // The provider includes disabled tasks and exposes typed fields in every locale.
            using var searcher = new ManagementObjectSearcher(
                @"root\Microsoft\Windows\TaskScheduler",
                "SELECT Actions, Triggers, Settings FROM MSFT_ScheduledTask",
                new System.Management.EnumerationOptions { Rewindable = false, BlockSize = 16, Timeout = budget });
            using var tasks = searcher.Get();
            int count = 0;
            foreach (ManagementObject task in tasks)
            {
                using (task)
                {
                    if (++count > 1024 || timer.Elapsed > budget) break;
                    if (task["Actions"] is not ManagementBaseObject[] actions ||
                        task["Triggers"] is not ManagementBaseObject[] triggers) continue;
                    foreach (var action in actions)
                    {
                        if (action.ClassPath.ClassName != "MSFT_TaskExecAction") continue;
                        var path = ThrottleStopAction(action["Execute"] as string);
                        if (path == null) continue;
                        bool? enabled = (task["Settings"] as ManagementBaseObject)?["Enabled"] as bool?;
                        foreach (var trigger in triggers)
                        {
                            best = SelectStartup(best, path, enabled, trigger.ClassPath.ClassName,
                                trigger["Enabled"] as bool?);
                            if (best.Enabled == true) return best;
                        }
                    }
                }
            }
        }
        catch (Exception) { /* Keep partial evidence on access denial, missing provider or timeout. */ }
        return best;
    }

    internal static (string? Path, bool? Enabled) SelectStartup(
        (string? Path, bool? Enabled) best, string path, bool? enabled, string triggerClass, bool? triggerEnabled)
    {
        if (triggerClass is not ("MSFT_TaskLogonTrigger" or "MSFT_TaskBootTrigger")) return best;
        bool? active = enabled & triggerEnabled;
        if (active == true || best.Path == null || best.Enabled == false && active == null)
            return (path, active);
        return best;
    }

    internal static string? ThrottleStopAction(string? execute)
    {
        if (string.IsNullOrWhiteSpace(execute) || execute.Length > 4096) return null;
        string path = Environment.ExpandEnvironmentVariables(execute.Trim().Trim('"'));
        return Path.GetFileName(path).Equals("ThrottleStop.exe", StringComparison.OrdinalIgnoreCase)
            ? path : null;
    }

    internal static CpuTunerStatus ReadConfig(CpuTunerStatus status, string? executable)
    {
        try
        {
            // Never resolve a task against our working directory, network shares or device paths.
            if (executable == null || executable.Length > 4096 || !Path.IsPathFullyQualified(executable) ||
                !char.IsAsciiLetter(executable[0]) || executable[1] != ':' || executable.AsSpan(2).Contains(':'))
                return status;
            var exe = new FileInfo(executable);
            if (exe.Directory == null || new DriveInfo(exe.Directory.Root.Name).DriveType != DriveType.Fixed)
                return status;
            for (var dir = exe.Directory; dir != null; dir = dir.Parent)
                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) return status;
            var ini = new FileInfo(Path.Combine(exe.DirectoryName!, "ThrottleStop.ini"));
            if (!ini.Exists || (ini.Attributes & FileAttributes.ReparsePoint) != 0) return status;
            status = status with { HasConfig = true };
            if (ini.Length > MaxIniBytes) return status;
            using var stream = new FileStream(ini.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] bytes = new byte[MaxIniBytes];
            int size = stream.ReadAtLeast(bytes, MaxIniBytes, throwOnEndOfStream: false);
            using var reader = new StreamReader(new MemoryStream(bytes, 0, size));
            bool voltage = false, power = false;
            while (reader.ReadLine() is { } line)
            {
                int split = line.IndexOf('=');
                if (split < 1 || line.AsSpan(split + 1).Trim().IsEmpty) continue;
                var key = line.AsSpan(0, split).Trim();
                voltage |= IsIndexedKey(key, "FIVRVoltage");
                power |= IsIndexedKey(key, "PowerLimitEAX") || IsIndexedKey(key, "PowerLimitEDX") ||
                         key.Equals("PL1", StringComparison.OrdinalIgnoreCase) ||
                         key.Equals("PL2", StringComparison.OrdinalIgnoreCase);
            }
            return status with { HasVoltageSettings = voltage, HasPowerSettings = power };
        }
        catch (Exception) { return status; }
    }

    private static bool IsIndexedKey(ReadOnlySpan<char> key, string prefix) =>
        key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
        key.Length > prefix.Length && !key[prefix.Length..].ContainsAnyExceptInRange('0', '9');
}
