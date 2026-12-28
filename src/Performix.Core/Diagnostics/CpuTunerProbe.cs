using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.ServiceProcess;

namespace PreySense.Core.Diagnostics;

/// <summary>
/// Observed processes, scheduled startup and saved keys. Null means unknown or not
/// examined, false means a completed check was negative. No hardware readback is implied.
/// </summary>
public sealed record CpuTunerStatus
{
    public bool? ThrottleStopRunning { get; init; }
    public bool? XtuServiceRunning { get; init; }
    public bool? XtuRunning { get; init; }
    public bool? TaskFound { get; init; }
    public bool? TaskEnabled { get; init; }
    public bool? HasConfig { get; init; }
    public bool? HasVoltageSettings { get; init; }
    public bool? HasPowerSettings { get; init; }
    /// <summary>Saved CPU core offset in profile 1 (index 0), in mV. No live readback.</summary>
    public double? SavedCoreMv { get; init; }
    /// <summary>Saved CPU cache offset in profile 1 (index 0), in mV. No live readback.</summary>
    public double? SavedCacheMv { get; init; }
}

public static class CpuTunerProbe
{
    private const int MaxIniBytes = 256 * 1024;
    private static readonly TimeSpan StartupBudget = TimeSpan.FromSeconds(3);

    public static bool IsInteractiveTunerRunning()
    {
        var processes = ReadProcesses(EnumerateProcesses(includePath: false));
        return processes.ThrottleStop == true || processes.Xtu == true;
    }

    /// <summary>Run off the UI thread. Each source can be unavailable independently.</summary>
    public static CpuTunerStatus Inspect()
    {
        var processes = ReadProcesses(EnumerateProcesses(includePath: true));
        var timer = Stopwatch.StartNew();
        var task = FindStartup(EnumerateStartupTasks(), () => timer.Elapsed);
        var status = new CpuTunerStatus
        {
            ThrottleStopRunning = processes.ThrottleStop,
            XtuRunning = processes.Xtu,
            XtuServiceRunning = IsXtuServiceRunning(static () =>
            {
                using var service = new ServiceController("XTU3SERVICE");
                return service.Status;
            }),
            TaskFound = task.Found,
            TaskEnabled = task.Enabled
        };
        return ReadConfig(status, processes.Path ?? task.Path);
    }

    internal static bool IsXtuClient(string name) =>
        name.Equals("PerfTune", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("XtuUi", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("XtuUiLauncher", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<(string? Name, string? Path)> EnumerateProcesses(bool includePath)
    {
        foreach (var process in Process.GetProcesses())
        {
            string? name = null, path = null;
            using (process)
            {
                try
                {
                    name = process.ProcessName;
                    if (includePath && name.Equals("ThrottleStop", StringComparison.OrdinalIgnoreCase))
                        path = process.MainModule?.FileName;
                }
                // An elevated process can reveal its name but deny MainModule access.
                catch (Exception e) when (ProbeFailed(e)) { }
            }
            yield return (name, path);
        }
    }

    internal static (bool? ThrottleStop, bool? Xtu, string? Path) ReadProcesses(
        IEnumerable<(string? Name, string? Path)> processes)
    {
        bool ts = false, xtu = false, complete = true;
        string? path = null;
        try
        {
            foreach (var process in processes)
            {
                if (string.IsNullOrEmpty(process.Name)) { complete = false; continue; }
                xtu |= IsXtuClient(process.Name);
                if (!process.Name.Equals("ThrottleStop", StringComparison.OrdinalIgnoreCase)) continue;
                ts = true;
                path ??= process.Path;
            }
        }
        catch (Exception e) when (ProbeFailed(e)) { complete = false; }
        return (ts || complete ? ts : null, xtu || complete ? xtu : null, path);
    }

    internal static bool? IsXtuServiceRunning(Func<ServiceControllerStatus> query)
    {
        try { return query() == ServiceControllerStatus.Running; }
        // ServiceController wraps ERROR_SERVICE_DOES_NOT_EXIST in InvalidOperationException.
        catch (Exception e) when (e.GetBaseException() is Win32Exception { NativeErrorCode: 1060 }) { return false; }
        catch (Exception e) when (ProbeFailed(e)) { return null; }
    }

    private static bool ProbeFailed(Exception e) => e is not (OutOfMemoryException or OperationCanceledException);

    internal static (string? Path, bool? Enabled, bool? Found) FindStartup(
        IEnumerable<(string? Path, bool? Enabled)> tasks, Func<TimeSpan> elapsed)
    {
        (string? Path, bool? Enabled) best = default;
        int count = 0;
        try
        {
            foreach (var task in tasks)
            {
                if (++count > 1024 || elapsed() >= StartupBudget) break;
                if (task.Path == null) continue;
                if (task.Enabled == true) return (task.Path, true, true);
                if (best.Path == null || best.Enabled == false && task.Enabled == null)
                    best = task;
            }
            if (count <= 1024 && elapsed() < StartupBudget)
                return (best.Path, best.Enabled, best.Path != null);
        }
        catch (Exception e) when (ProbeFailed(e)) { }
        // A partial scan can prove a task exists, but an unseen enabled task
        // could still override a disabled one.
        return (best.Path, null, best.Path != null ? true : null);
    }

    private static IEnumerable<(string? Path, bool? Enabled)> EnumerateStartupTasks()
    {
        // Yield one result per task, including unrelated tasks, to enforce the count limit.
        using var searcher = new ManagementObjectSearcher(
            @"root\Microsoft\Windows\TaskScheduler",
            "SELECT Actions, Triggers, Settings FROM MSFT_ScheduledTask",
            new System.Management.EnumerationOptions { Rewindable = false, BlockSize = 16, Timeout = StartupBudget });
        using var tasks = searcher.Get();
        foreach (ManagementObject task in tasks)
        {
            (string? Path, bool? Enabled) best = default;
            using (task)
            {
                if (task["Actions"] is ManagementBaseObject[] actions &&
                    task["Triggers"] is ManagementBaseObject[] triggers)
                {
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
                        }
                    }
                }
            }
            yield return best;
        }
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
            if (executable == null) return status;
            if (executable.Length > 4096 || !Path.IsPathFullyQualified(executable) ||
                !char.IsAsciiLetter(executable[0]) || executable[1] != ':' || executable.AsSpan(2).Contains(':'))
                return status with { HasConfig = false };
            var exe = new FileInfo(executable);
            if (exe.Directory == null || new DriveInfo(exe.Directory.Root.Name).DriveType != DriveType.Fixed)
                return status;
            for (var dir = exe.Directory; dir != null; dir = dir.Parent)
                if ((File.GetAttributes(dir.FullName) & FileAttributes.ReparsePoint) != 0) return status;
            var ini = new FileInfo(Path.Combine(exe.DirectoryName!, "ThrottleStop.ini"));
            // FileInfo.Exists also returns false on access denial. Only a verified
            // missing file is negative. Unreadable saved settings stay unknown.
            if ((File.GetAttributes(ini.FullName) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                return status;
            status = status with { HasConfig = true };
            if (ini.Length > MaxIniBytes) return status;
            using var stream = new FileStream(ini.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] bytes = new byte[MaxIniBytes + 1];
            int size = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (size > MaxIniBytes) return status;
            using var reader = new StreamReader(new MemoryStream(bytes, 0, size));
            return ReadSettings(status, reader);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return status with { HasConfig = false };
        }
        catch (Exception e) when (ProbeFailed(e)) { return status; }
    }

    internal static CpuTunerStatus ReadSettings(CpuTunerStatus status, TextReader reader)
    {
        bool voltage = false, power = false, inThrottleStop = false;
        int sections = 0;
        string? core = null, cache = null, coreUnlock = null, cacheUnlock = null;
        while (reader.ReadLine() is { } line)
        {
            var text = line.AsSpan().Trim();
            if (text.StartsWith("["))
            {
                inThrottleStop = text.Equals("[ThrottleStop]", StringComparison.OrdinalIgnoreCase);
                if (inThrottleStop) sections++;
                continue;
            }
            int split = text.IndexOf('=');
            if (split < 1) continue;
            var key = text[..split].Trim();
            var value = text[(split + 1)..].Trim();
            if (!value.IsEmpty)
            {
                voltage |= IsIndexedKey(key, "FIVRVoltage");
                power |= IsIndexedKey(key, "PowerLimitEAX") || IsIndexedKey(key, "PowerLimitEDX") ||
                         key.Equals("PL1", StringComparison.OrdinalIgnoreCase) ||
                         key.Equals("PL2", StringComparison.OrdinalIgnoreCase);
            }

            // First digit selects the plane (0 core, 1 GPU, 2 cache), second the
            // zero-based profile. A duplicate, even an empty one, is ambiguous.
            if (!inThrottleStop) continue;
            if (key.Equals("FIVRVoltage00", StringComparison.OrdinalIgnoreCase))
                core = core == null ? value.ToString() : string.Empty;
            else if (key.Equals("FIVRVoltage20", StringComparison.OrdinalIgnoreCase))
                cache = cache == null ? value.ToString() : string.Empty;
            else if (key.Equals("UnlockVoltage00", StringComparison.OrdinalIgnoreCase))
                coreUnlock = coreUnlock == null ? value.ToString() : string.Empty;
            else if (key.Equals("UnlockVoltage20", StringComparison.OrdinalIgnoreCase))
                cacheUnlock = cacheUnlock == null ? value.ToString() : string.Empty;
        }
        return status with
        {
            HasVoltageSettings = voltage,
            HasPowerSettings = power,
            SavedCoreMv = sections == 1 && coreUnlock == "1" ? DecodeOffset(core) : null,
            SavedCacheMv = sections == 1 && cacheUnlock == "1" ? DecodeOffset(cache) : null
        };
    }

    private static double? DecodeOffset(string? packed)
    {
        // https://github.com/mihic/linux-intel-undervolt#finding-voltage-offsets
        // Accept only the observed offset-only form. Bits 31:21 are a signed
        // 11-bit quantity in units of 1/1024 V. Other FIVR modes remain unknown.
        if (packed is not { Length: 10 } || !packed.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
            !uint.TryParse(packed.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint raw) ||
            (raw & 0x001F_FFFF) != 0)
            return null;

        return (unchecked((int)raw) >> 21) * (1000d / 1024);
    }

    private static bool IsIndexedKey(ReadOnlySpan<char> key, string prefix) =>
        key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
        key.Length > prefix.Length && !key[prefix.Length..].ContainsAnyExceptInRange('0', '9');
}
