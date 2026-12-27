using System.Diagnostics;
using System.Globalization;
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
    /// <summary>Saved CPU core offset in profile 1 (index 0), in mV. No live readback.</summary>
    public double? SavedCoreMv { get; init; }
    /// <summary>Saved CPU cache offset in profile 1 (index 0), in mV. No live readback.</summary>
    public double? SavedCacheMv { get; init; }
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
            byte[] bytes = new byte[MaxIniBytes + 1];
            int size = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (size > MaxIniBytes) return status;
            using var reader = new StreamReader(new MemoryStream(bytes, 0, size));
            return ReadSettings(status, reader);
        }
        catch (Exception) { return status; }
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
