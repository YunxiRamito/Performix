using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace PreySense.Mode;

/// <summary>One SUB_PROCESSOR setting exposed by <see cref="CpuScheduling"/>.</summary>
public sealed record CpuPowerSetting(string Key, Guid Guid, string Name, int Minimum, int Maximum);

/// <summary>
/// Driverless CPU scheduling via the Windows power scheme (SUB_PROCESSOR), ported from
/// reverse/intel-oc/IntelOcProbe.ps1. Values are GUIDs/indices from that probe; nothing here
/// changes a scheme's identity. Only the selected scheme's AC/DC settings are edited.
/// </summary>
public static class CpuScheduling
{
    /// <summary>SUB_PROCESSOR subgroup GUID (IntelOcProbe.ps1:87).</summary>
    public const string SubProcessorGuid = "54533251-82be-4824-96c1-47b60b740d00";

    public static readonly CpuPowerSetting MaxProcessorState =
        new("PROCTHROTTLEMAX", Guid.Parse("bc5038f7-23e0-4960-96da-33abaf5935ec"), "Maximum processor state", 0, 100);

    public static readonly CpuPowerSetting BoostMode =
        new("PERFBOOSTMODE", Guid.Parse("be337238-0d82-4146-a960-4f3749d470c7"), "Processor performance boost mode", 0, 6);

    public static readonly CpuPowerSetting Epp =
        new("PERFEPP", Guid.Parse("36687f9e-e3a5-4dbf-b1dc-15eb381c6863"), "Processor energy performance preference", 0, 100);

    public static readonly CpuPowerSetting CoreParkingMin =
        new("CPMINCORES", Guid.Parse("0cc5b647-c1df-4637-891a-dec35c318583"), "Core parking min cores", 0, 100);

    public static readonly CpuPowerSetting CoreParkingMax =
        new("CPMAXCORES", Guid.Parse("ea062031-0e34-4ff1-9b6d-eb1059334028"), "Core parking max cores", 0, 100);

    public static readonly CpuPowerSetting MaxProcessorFrequency =
        new("PROCFREQMAX", Guid.Parse("75b0ae3f-bce9-45a7-8c89-c9611c25e100"), "Maximum processor frequency", 0, 8000);

    public static readonly CpuPowerSetting MinProcessorState =
        new("PROCTHROTTLEMIN", Guid.Parse("893dee8e-2bef-41e0-89c6-b55d0929964c"), "Minimum processor state", 0, 100);

    public static readonly CpuPowerSetting IdleDisable =
        new("IDLEDISABLE", Guid.Parse("5d76a2ca-e8c0-402f-a133-2158492d58ad"), "Processor idle disable", 0, 1);

    public static readonly CpuPowerSetting ThrottleStates =
        new("THROTTLESTATES", Guid.Parse("3b04d4fd-1cc7-4f23-ab1c-d1337819c4bb"), "Allow throttle states", 0, 1);

    public static readonly CpuPowerSetting SystemCoolingPolicy =
        new("SYSCOOLPOL", Guid.Parse("94d3a615-a899-4ac5-ae2b-e4d8f634367f"), "System cooling policy", 0, 1);

    public static readonly IReadOnlyList<CpuPowerSetting> MainSettings =
        [MaxProcessorState, BoostMode, Epp, CoreParkingMin, CoreParkingMax, MaxProcessorFrequency];

    public static readonly IReadOnlyList<CpuPowerSetting> AdvancedSettings =
        [MinProcessorState, IdleDisable, ThrottleStates, SystemCoolingPolicy];

    /// <summary>One AC/DC pair of values for a SUB_PROCESSOR setting.</summary>
    public sealed record CpuScheduleValues(
        int MaxProcessorState,
        int BoostMode,
        int Epp,
        int CoreParkingMin,
        int CoreParkingMax,
        int MaxFrequencyMhz = 0)
    {
        public static CpuScheduleValues Default(
            int maxState, int boost, int epp, int minCores = 100, int maxCores = 100, int maxFrequencyMhz = 0) =>
            new(Math.Clamp(maxState, 0, 100), Math.Clamp(boost, 0, 6), Math.Clamp(epp, 0, 100),
                Math.Clamp(minCores, 0, 100), Math.Clamp(maxCores, 0, 100), Math.Clamp(maxFrequencyMhz, 0, 8000));

        public CpuScheduleValues Clamp() => new(
            Math.Clamp(MaxProcessorState, 0, 100),
            Math.Clamp(BoostMode, 0, 6),
            Math.Clamp(Epp, 0, 100),
            Math.Clamp(CoreParkingMin, 0, 100),
            Math.Clamp(CoreParkingMax, 0, 100),
            Math.Clamp(MaxFrequencyMhz, 0, 8000));
    }

    /// <summary>Per-mode AC/DC schedule (Quiet/Eco conservative, Turbo fully open).</summary>
    public sealed class CpuScheduleConfig
    {
        public CpuScheduleValues Ac { get; set; } = CpuScheduleValues.Default(100, 1, 0);
        public CpuScheduleValues Dc { get; set; } = CpuScheduleValues.Default(100, 1, 0);
        // Older profiles always owned both sides. A new one-sided edit only owns
        // the selected source, even after a restart or a later mode switch.
        public bool ApplyAc { get; set; } = true;
        public bool ApplyDc { get; set; } = true;

        public static CpuScheduleConfig DefaultForMode(byte mode) => mode switch
        {
            0 => new() { Ac = CpuScheduleValues.Default(70, 0, 60), Dc = CpuScheduleValues.Default(50, 0, 80) },   // Quiet
            6 => new() { Ac = CpuScheduleValues.Default(60, 0, 70), Dc = CpuScheduleValues.Default(40, 0, 90) },   // Eco
            1 => new() { Ac = CpuScheduleValues.Default(90, 1, 30), Dc = CpuScheduleValues.Default(75, 1, 50) },   // Balanced
            4 => new() { Ac = CpuScheduleValues.Default(100, 2, 10), Dc = CpuScheduleValues.Default(90, 1, 25) },  // Performance
            _ => new() { Ac = CpuScheduleValues.Default(100, 2, 0), Dc = CpuScheduleValues.Default(100, 2, 0) }     // Turbo
        };

        public CpuScheduleValues For(bool ac) => (ac ? Ac : Dc).Clamp();
    }

    private static readonly Guid SubProcessorGuidValue = Guid.Parse(SubProcessorGuid);

    private static IEnumerable<(CpuPowerSetting Setting, int Value)> Settings(CpuScheduleValues values)
    {
        yield return (MaxProcessorState, values.MaxProcessorState);
        yield return (BoostMode, values.BoostMode);
        yield return (Epp, values.Epp);
        yield return (CoreParkingMin, values.CoreParkingMin);
        yield return (CoreParkingMax, values.CoreParkingMax);
        yield return (MaxProcessorFrequency, values.MaxFrequencyMhz);
    }

    private static string[] WriteArguments(string scheme, bool ac, CpuPowerSetting setting, int value) =>
        [ac ? "/setacvalueindex" : "/setdcvalueindex", scheme, "SUB_PROCESSOR",
            setting.Guid.ToString(), value.ToString(System.Globalization.CultureInfo.InvariantCulture)];

    /// <summary>Builds the powercfg calls for one side on a scheme supporting all six settings.</summary>
    public static IEnumerable<string[]> BuildApplyArguments(CpuScheduleValues values, bool ac)
    {
        foreach (var (setting, value) in Settings(values.Clamp()))
            yield return WriteArguments("SCHEME_CURRENT", ac, setting, value);
        yield return ["/setactive", "SCHEME_CURRENT"];
    }

    private static readonly object ApplyGate = new();

    public static bool TryApply(CpuScheduleConfig config, out string status) =>
        TryApply(config, true, true, out status);

    /// <summary>Manual edits own only the requested side. A mode switch owns both.</summary>
    public static bool TryApply(CpuScheduleConfig config, bool applyAc, bool applyDc, out string status)
    {
        lock (ApplyGate)
            return TryApply(config, new WindowsScheme(), out status, applyAc, applyDc);
    }

    // The mode switch and editor can be separated by an await. Pin both writes and
    // readback to the verified plan, including native-to-powercfg fallback.
    public static bool TryApplyToScheme(Guid scheme, CpuScheduleConfig config, bool applyAc, bool applyDc,
        out string status)
    {
        lock (ApplyGate)
            return TryApply(config, new WindowsScheme(), out status, applyAc, applyDc, scheme);
    }

    private readonly record struct Change(bool Ac, CpuPowerSetting Setting, uint Before, uint After);

    internal static bool TryApply(CpuScheduleConfig config, IPowerScheme power, out string status,
        bool applyAc = true, bool applyDc = true, Guid? expectedScheme = null)
    {
        if (config is null || (!applyAc && !applyDc))
        {
            status = "Select a CPU schedule and power source.";
            return false;
        }

        var written = new List<Change>(12);
        Guid scheme = default;
        bool activated = false, verified = false;
        status = "Could not read the active CPU power settings.";
        try
        {
            var ac = config.For(true);
            var dc = config.For(false);
            // Probe both sides before touching either. An absent PROCFREQMAX can
            // only satisfy an uncapped request. Access denied is never absence.
            if (power.Active() is not Guid active) return false;
            if (expectedScheme.HasValue && expectedScheme != active)
            {
                status = "The active power scheme changed before CPU scheduling.";
                return false;
            }
            scheme = active;
            if (!TryReadSide(power, scheme, true, out var oldAc, out bool acFrequency) ||
                !TryReadSide(power, scheme, false, out var oldDc, out bool dcFrequency))
                return false;
            if ((applyAc && !ValidMaximum(power, scheme, true, ac, out status)) ||
                (applyDc && !ValidMaximum(power, scheme, false, dc, out status))) return false;
            if ((applyAc && !acFrequency && ac.MaxFrequencyMhz != 0) ||
                (applyDc && !dcFrequency && dc.MaxFrequencyMhz != 0))
            {
                status = "PROCFREQMAX is unavailable on this power scheme.";
                return false;
            }

            if ((applyAc && !TryWriteSide(power, scheme, true, oldAc, ac, written, out status)) ||
                (applyDc && !TryWriteSide(power, scheme, false, oldDc, dc, written, out status)))
                return false;

            // Pin fallback calls to the same plan and activate only once, after both sides.
            if (power.Active() != scheme)
            {
                status = "The active power scheme changed during CPU scheduling.";
                return false;
            }
            if (written.Count > 0)
            {
                activated = TryRefreshActive(power, scheme, out status);
                if (!activated)
                {
                    if (string.IsNullOrWhiteSpace(status)) status = "Could not activate the CPU power scheme.";
                    return false;
                }
            }

            if ((applyAc && (!TryReadSide(power, scheme, true, out var actualAc, out bool hasAcFrequency) ||
                            actualAc != ac || hasAcFrequency != acFrequency)) ||
                (applyDc && (!TryReadSide(power, scheme, false, out var actualDc, out bool hasDcFrequency) ||
                            actualDc != dc || hasDcFrequency != dcFrequency)) || power.Active() != scheme)
            {
                status = "Windows CPU settings did not match the requested AC/DC schedule.";
                return false;
            }
            verified = true;
            status = "CPU scheduling applied.";
            return true;
        }
        catch (Exception ex)
        {
            status = $"CPU scheduling failed: {ex.Message}";
            return false;
        }
        finally
        {
            if (!verified && written.Count > 0 && !TryRestore(power, scheme, written, activated))
                status += " Some previous CPU settings could not be restored.";
        }
    }

    public static bool TryReadCurrent(out CpuScheduleValues ac, out CpuScheduleValues dc)
        => TryReadCurrent(null, out ac, out dc);

    public static bool TryReadCurrent(Guid? expectedScheme, out CpuScheduleValues ac, out CpuScheduleValues dc)
    {
        ac = dc = CpuScheduleValues.Default(100, 1, 0);
        try
        {
            var power = new WindowsScheme();
            return power.Active() is Guid scheme &&
                (!expectedScheme.HasValue || expectedScheme == scheme) &&
                TryReadSide(power, scheme, true, out ac, out _) &&
                TryReadSide(power, scheme, false, out dc, out _) &&
                power.Active() == scheme;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Read a specific plan for the editor without activating it.</summary>
    public static CpuScheduleConfig? ReadScheme(Guid scheme)
    {
        try
        {
            var power = new WindowsScheme();
            return scheme != Guid.Empty &&
                TryReadSide(power, scheme, true, out var ac, out _) &&
                TryReadSide(power, scheme, false, out var dc, out _)
                ? new CpuScheduleConfig { Ac = ac, Dc = dc } : null;
        }
        catch (Exception) { return null; }
    }

    public static int? ReadMinimum(Guid scheme, bool ac)
    {
        try
        {
            return scheme != Guid.Empty &&
                new WindowsScheme().Read(scheme, ac, MinProcessorState, out uint min) == 0 && min <= 100
                ? (int)min : null;
        }
        catch (Exception) { return null; }
    }

    private static bool ValidMaximum(IPowerScheme power, Guid id, bool ac, CpuScheduleValues target, out string error)
    {
        error = "Could not read the minimum processor state for the selected power plan.";
        if (power.Read(id, ac, MinProcessorState, out uint min) != 0 || min > 100) return false;
        error = "The maximum processor state cannot be lower than the power plan minimum.";
        if (target.MaxProcessorState < min) return false;
        error = string.Empty;
        return true;
    }

    private static bool TryRefreshActive(IPowerScheme power, Guid scheme, out string error)
    {
        error = "The active power scheme changed during CPU scheduling.";
        if (power.Active() != scheme) return false;
        if (!power.Activate(scheme) &&
            (power.Active() != scheme || !power.Run(["/setactive", scheme.ToString()], out error))) return false;
        if (power.Active() != scheme) return false;
        error = string.Empty;
        return true;
    }

    public static bool TryRestoreSchemes(IReadOnlyDictionary<Guid, CpuScheduleConfig> baselines, out string status)
    {
        lock (ApplyGate)
            return TryRestoreSchemes(baselines, new WindowsScheme(), out status);
    }

    // Reset is the only multi-plan write. Never briefly select each inactive plan:
    // doing so can trigger OEM profile changes. Verify the entire batch before its
    // first write, and roll back just the changes we made if any plan rejects it.
    internal static bool TryRestoreSchemes(IReadOnlyDictionary<Guid, CpuScheduleConfig> baselines,
        IPowerScheme power, out string status)
    {
        status = "CPU schedules reset.";
        if (baselines.Count == 0) return true;
        var pending = new List<(Guid Id, CpuScheduleConfig Before, CpuScheduleConfig Target, List<Change> Changes)>();
        bool complete = false, activated = false;
        Guid active = default;
        try
        {
            if (power.Active() is not Guid original)
            {
                status = "Could not read the active CPU power settings.";
                return false;
            }
            active = original;
            foreach (var (id, target) in baselines)
            {
                if (id == Guid.Empty || target?.Ac is null || target.Dc is null ||
                    target.Ac != target.Ac.Clamp() || target.Dc != target.Dc.Clamp() ||
                    !TryReadSide(power, id, true, out var ac, out bool acFrequency) ||
                    !TryReadSide(power, id, false, out var dc, out bool dcFrequency) ||
                    (!acFrequency && target.Ac.MaxFrequencyMhz != 0) ||
                    (!dcFrequency && target.Dc.MaxFrequencyMhz != 0))
                {
                    status = $"Cannot restore CPU settings for Windows power plan {id}.";
                    return false;
                }
                if (!ValidMaximum(power, id, true, target.Ac, out status) ||
                    !ValidMaximum(power, id, false, target.Dc, out status)) return false;
                pending.Add((id, new CpuScheduleConfig { Ac = ac, Dc = dc }, target, new List<Change>(12)));
            }

            foreach (var (id, before, target, changes) in pending)
            {
                if (power.Active() != active)
                {
                    status = "The active power scheme changed during CPU scheduling.";
                    return false;
                }
                if (!TryWriteSide(power, id, true, before.Ac, target.Ac, changes, out status) ||
                    !TryWriteSide(power, id, false, before.Dc, target.Dc, changes, out status)) return false;
                if (id == active && changes.Count > 0)
                {
                    activated = TryRefreshActive(power, id, out status);
                    if (!activated)
                    {
                        status = "Could not refresh the active Windows power plan.";
                        return false;
                    }
                }
                if (!TryReadSide(power, id, true, out var actualAc, out _) || actualAc != target.Ac ||
                    !TryReadSide(power, id, false, out var actualDc, out _) || actualDc != target.Dc ||
                    power.Active() != active)
                {
                    status = $"Could not verify the restored CPU settings for Windows power plan {id}.";
                    return false;
                }
            }
            complete = true;
            status = "CPU schedules reset.";
            return true;
        }
        catch (Exception ex)
        {
            status = $"Could not restore Windows CPU settings: {ex.Message}";
            return false;
        }
        finally
        {
            if (!complete)
                for (int i = pending.Count - 1; i >= 0; i--)
                {
                    var step = pending[i];
                    if (!TryRestore(power, step.Id, step.Changes, activated && step.Id == active))
                        status += $" Rollback incomplete for {step.Id}.";
                }
        }
    }

    private static bool TryWriteSide(IPowerScheme power, Guid scheme, bool ac, CpuScheduleValues before,
        CpuScheduleValues values, List<Change> written, out string status)
    {
        foreach (var (old, next) in Settings(before).Zip(Settings(values)))
        {
            if (old.Value == next.Value) continue;
            var change = new Change(ac, next.Setting, (uint)old.Value, (uint)next.Value);
            if (!TryReplace(power, scheme, change, out string error))
            {
                status = $"{(ac ? "AC" : "DC")} {next.Setting.Key}: {error}";
                return false;
            }
            written.Add(change);
        }
        status = string.Empty;
        return true;
    }

    private static bool TryReplace(IPowerScheme power, Guid scheme, Change entry, out string error)
    {
        bool Unchanged() => power.Read(scheme, entry.Ac, entry.Setting, out uint value) == 0 &&
            value == entry.Before;

        error = "The power setting changed or became unavailable.";
        if (!Unchanged()) return false;
        if (power.Write(scheme, entry.Ac, entry.Setting, entry.After)) return true;
        // The setting might have changed during the failed native write.
        return Unchanged() && power.Run(
            WriteArguments(scheme.ToString(), entry.Ac, entry.Setting, (int)entry.After), out error);
    }

    private static bool TryRestore(IPowerScheme power, Guid scheme, List<Change> written, bool activated)
    {
        bool restored = true, changed = false;
        for (int i = written.Count - 1; i >= 0; i--)
        {
            var entry = written[i];
            try
            {
                // Never restore an entire plan or replace an intervening edit.
                if (power.Read(scheme, entry.Ac, entry.Setting, out uint value) != 0) { restored = false; continue; }
                if (value == entry.Before) continue;
                var reverse = entry with { Before = entry.After, After = entry.Before };
                if (value != entry.After || !TryReplace(power, scheme, reverse, out _))
                {
                    restored = false;
                    continue;
                }
                changed = true;
                if (power.Read(scheme, entry.Ac, entry.Setting, out value) != 0 || value != entry.Before)
                    restored = false;
            }
            catch (Exception) { restored = false; }
        }
        if (!activated || !changed) return restored;
        try { return (power.Active() != scheme || TryRefreshActive(power, scheme, out _)) && restored; }
        catch (Exception) { return false; }
    }

    private static bool TryReadSide(IPowerScheme power, Guid scheme, bool ac, out CpuScheduleValues values,
        out bool hasFrequency)
    {
        values = CpuScheduleValues.Default(100, 1, 0);
        hasFrequency = false;
        bool Read(CpuPowerSetting setting, out int value)
        {
            uint rc = power.Read(scheme, ac, setting, out uint raw);
            value = (int)raw;
            return rc == 0 && raw <= setting.Maximum;
        }

        if (!Read(MaxProcessorState, out int maxState) || !Read(BoostMode, out int boost) ||
            !Read(Epp, out int epp) || !Read(CoreParkingMin, out int minCores) ||
            !Read(CoreParkingMax, out int maxCores))
            return false;

        uint result = power.Read(scheme, ac, MaxProcessorFrequency, out uint frequency);
        hasFrequency = result == 0;
        // ERROR_FILE_NOT_FOUND, ERROR_PATH_NOT_FOUND, ERROR_NOT_SUPPORTED, ERROR_NOT_FOUND.
        if (result is 2 or 3 or 50 or 1168) frequency = 0;
        else if (!hasFrequency || frequency > MaxProcessorFrequency.Maximum) return false;

        values = new(maxState, boost, epp, minCores, maxCores, (int)frequency);
        return true;
    }

    internal interface IPowerScheme
    {
        Guid? Active();
        uint Read(Guid scheme, bool ac, CpuPowerSetting setting, out uint value);
        bool Write(Guid scheme, bool ac, CpuPowerSetting setting, uint value);
        bool Activate(Guid scheme);
        bool Run(string[] arguments, out string error);
    }

    internal sealed class WindowsScheme : IPowerScheme
    {
        public Guid? Active()
        {
            IntPtr pointer = IntPtr.Zero;
            try
            {
                return PowerGetActiveScheme(IntPtr.Zero, out pointer) == 0 && pointer != IntPtr.Zero
                    ? Marshal.PtrToStructure<Guid>(pointer) : null;
            }
            finally
            {
                if (pointer != IntPtr.Zero) LocalFree(pointer);
            }
        }

        public uint Read(Guid scheme, bool ac, CpuPowerSetting setting, out uint value)
        {
            Guid group = SubProcessorGuidValue, key = setting.Guid;
            return ac
                ? PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref group, ref key, out value)
                : PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref group, ref key, out value);
        }

        public bool Write(Guid scheme, bool ac, CpuPowerSetting setting, uint value)
        {
            Guid group = SubProcessorGuidValue, key = setting.Guid;
            return (ac
                ? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref group, ref key, value)
                : PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref group, ref key, value)) == 0;
        }

        public bool Activate(Guid scheme) => PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0;
        public bool Run(string[] arguments, out string error) => RunPowerCfg(arguments, out error);
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupOfPowerSettingsGuid,
        ref Guid powerSettingGuid,
        out uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupOfPowerSettingsGuid,
        ref Guid powerSettingGuid,
        out uint dcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupOfPowerSettingsGuid,
        ref Guid powerSettingGuid,
        uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteDCValueIndex(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupOfPowerSettingsGuid,
        ref Guid powerSettingGuid,
        uint dcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    /// <summary>Reveals hidden SUB_PROCESSOR settings in the Windows power UI (restores them after).</summary>
    public static bool SetHiddenAttributes(bool hidden, out string status)
    {
        string flag = hidden ? "+ATTRIB_HIDE" : "-ATTRIB_HIDE";
        var failures = new List<string>();
        foreach (var setting in MainSettings.Concat(AdvancedSettings))
        {
            if (!RunPowerCfg(["-attributes", "SUB_PROCESSOR", setting.Guid.ToString(), flag], out string error))
                failures.Add($"{setting.Key}: {error}");
        }
        status = failures.Count == 0 ? $"hidden={hidden}" : string.Join("; ", failures);
        return failures.Count == 0;
    }

    private static bool RunPowerCfg(IEnumerable<string> arguments, out string error)
    {
        error = string.Empty;
        try
        {
            var outputEncoding = System.Text.CodePagesEncodingProvider.Instance.GetEncoding(
                System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = outputEncoding,
                StandardErrorEncoding = outputEncoding
            };
            foreach (string arg in arguments) info.ArgumentList.Add(arg);
            using var process = Process.Start(info);
            if (process is null) { error = "could not start powercfg"; return false; }

            // W1: read both streams asynchronously (avoids the classic ReadToEnd/ReadToEnd pipe
            // deadlock) and kill the tree when the timeout expires instead of leaving a zombie.
            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(4000))
            {
                try { process.Kill(entireProcessTree: true); }
                catch (Exception killEx) { error = $"powercfg timed out and could not be killed: {killEx.Message}"; }
                error = string.IsNullOrEmpty(error) ? "powercfg timed out after 4000 ms" : error;
                return false;
            }
            if (!Task.WaitAll(new Task[] { stdoutTask, stderrTask }, 1000))
            {
                error = "powercfg output could not be drained after exit";
                return false;
            }
            string stdout = stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : string.Empty;
            string stderr = stderrTask.IsCompletedSuccessfully ? stderrTask.Result : string.Empty;
            if (process.ExitCode == 0) return true;
            error = (stderr + stdout).Trim();
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
