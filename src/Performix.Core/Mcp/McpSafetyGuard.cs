using System;
using System.Collections.Generic;
using PreySense.Mode;

namespace PreySense.Core.Mcp;

/// <summary>
/// Pure, dependency-free safety validation and clamping rules enforced on all MCP control requests.
/// </summary>
public static class McpSafetyGuard
{
    public const int HighTempFloorCelsius = FanScheduler.HighTempFloorCelsius;
    public const int HighTempMinDutyPercent = FanScheduler.HighTempMinDutyPercent;

    public const int MinGpuCoreOffsetMhz = -200;
    public const int MaxGpuCoreOffsetMhz = 500;
    public const int MinGpuMemoryOffsetMhz = -500;
    public const int MaxGpuMemoryOffsetMhz = 3000;

    private static readonly HashSet<string> AllowedMethods = new(StringComparer.Ordinal)
    {
        PerformixMcpProtocol.Methods.GetTelemetry,
        PerformixMcpProtocol.Methods.GetProfiles,
        PerformixMcpProtocol.Methods.SetPowerMode,
        PerformixMcpProtocol.Methods.SetCpuSchedule,
        PerformixMcpProtocol.Methods.ResetCpuSchedule,
        PerformixMcpProtocol.Methods.SetFanCurve,
        PerformixMcpProtocol.Methods.SetForegroundBindings,
        PerformixMcpProtocol.Methods.SetGpuClockOffset,
        PerformixMcpProtocol.Methods.SetDisplay,
        PerformixMcpProtocol.Methods.SetLighting
    };

    public static bool IsAllowedMethod(string? method) =>
        !string.IsNullOrEmpty(method) && AllowedMethods.Contains(method);

    public static bool TryParsePowerMode(string? input, out byte mode, out string canonicalName)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            mode = 0;
            canonicalName = string.Empty;
            return false;
        }

        switch (input.Trim().ToLowerInvariant())
        {
            case "eco" or "6" or "0x06" or "0x6":
                mode = 6;
                canonicalName = "Eco";
                return true;
            case "quiet" or "silent" or "0" or "0x00" or "0x0":
                mode = 0;
                canonicalName = "Quiet";
                return true;
            case "balanced" or "normal" or "default" or "1" or "0x01" or "0x1":
                mode = 1;
                canonicalName = "Balanced";
                return true;
            case "performance" or "extreme" or "4" or "0x04" or "0x4":
                mode = 4;
                canonicalName = "Performance";
                return true;
            case "turbo" or "beast" or "5" or "0x05" or "0x5":
                mode = 5;
                canonicalName = "Turbo";
                return true;
            default:
                mode = 0;
                canonicalName = string.Empty;
                return false;
        }
    }

    public static string PowerModeToName(byte mode) => mode switch
    {
        0 => "Quiet",
        1 => "Balanced",
        4 => "Performance",
        5 => "Turbo",
        6 => "Eco",
        _ => "Unknown"
    };

    public static bool TryParseFanControlMode(string? input, out FanControlMode controlMode)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            controlMode = FanControlMode.Auto;
            return false;
        }

        switch (input.Trim().ToLowerInvariant())
        {
            case "auto" or "0":
                controlMode = FanControlMode.Auto;
                return true;
            case "max" or "1":
                controlMode = FanControlMode.Max;
                return true;
            case "custom" or "staged" or "2":
                controlMode = FanControlMode.Custom;
                return true;
            case "curve" or "3":
                controlMode = FanControlMode.Curve;
                return true;
            default:
                controlMode = FanControlMode.Auto;
                return false;
        }
    }

    public static (int[] Temps, int[] Duties, List<string> Adjustments) SanitizeFanCurve(
        int[]? rawTemps,
        int[]? rawDuties,
        string channelLabel)
    {
        string label = string.IsNullOrWhiteSpace(channelLabel) ? "fan" : channelLabel.Trim();

        if (rawTemps is null || rawTemps.Length != GHelperFanCurve.PointCount)
        {
            throw new ArgumentException(
                $"{label} temperatures must contain exactly {GHelperFanCurve.PointCount} points.",
                nameof(rawTemps));
        }

        if (rawDuties is null || rawDuties.Length != GHelperFanCurve.PointCount)
        {
            throw new ArgumentException(
                $"{label} duties must contain exactly {GHelperFanCurve.PointCount} points.",
                nameof(rawDuties));
        }

        var adjustments = new List<string>();
        int[] temps = GHelperFanCurve.FixTemperatures(rawTemps);
        int[] duties = GHelperFanCurve.FixDuties(rawDuties);

        for (int i = 0; i < GHelperFanCurve.PointCount; i++)
        {
            if (temps[i] != rawTemps[i])
            {
                adjustments.Add($"{label}[{i}] temperature adjusted from {rawTemps[i]}°C to {temps[i]}°C");
            }
        }

        for (int i = 0; i < GHelperFanCurve.PointCount; i++)
        {
            if (duties[i] != rawDuties[i])
            {
                adjustments.Add($"{label}[{i}] duty clamped from {rawDuties[i]}% to {duties[i]}%");
            }
        }

        // Thermal safety floor: prevent dangerously low fan duty at high temperatures.
        for (int i = 0; i < GHelperFanCurve.PointCount; i++)
        {
            if (temps[i] >= HighTempFloorCelsius && duties[i] < HighTempMinDutyPercent)
            {
                int before = duties[i];
                duties[i] = HighTempMinDutyPercent;
                adjustments.Add($"{label}[{i}] at {temps[i]}°C raised from {before}% to safety floor {HighTempMinDutyPercent}%");
            }
        }

        return (temps, duties, adjustments);
    }

    public static (CpuScheduling.CpuScheduleValues Values, List<string> Adjustments) SanitizeCpuSchedule(
        CpuScheduling.CpuScheduleValues raw,
        string sideLabel)
    {
        ArgumentNullException.ThrowIfNull(raw);
        string label = string.IsNullOrWhiteSpace(sideLabel) ? "cpu" : sideLabel.Trim();

        var clamped = raw.Clamp();
        var adjustments = new List<string>();

        if (clamped.MaxProcessorState != raw.MaxProcessorState)
            adjustments.Add($"{label}.max_processor_state clamped from {raw.MaxProcessorState} to {clamped.MaxProcessorState}");
        if (clamped.BoostMode != raw.BoostMode)
            adjustments.Add($"{label}.boost_mode clamped from {raw.BoostMode} to {clamped.BoostMode}");
        if (clamped.Epp != raw.Epp)
            adjustments.Add($"{label}.epp clamped from {raw.Epp} to {clamped.Epp}");
        if (clamped.CoreParkingMin != raw.CoreParkingMin)
            adjustments.Add($"{label}.core_parking_min clamped from {raw.CoreParkingMin} to {clamped.CoreParkingMin}");
        if (clamped.CoreParkingMax != raw.CoreParkingMax)
            adjustments.Add($"{label}.core_parking_max clamped from {raw.CoreParkingMax} to {clamped.CoreParkingMax}");
        if (clamped.MaxFrequencyMhz != raw.MaxFrequencyMhz)
            adjustments.Add($"{label}.max_frequency_mhz clamped from {raw.MaxFrequencyMhz} to {clamped.MaxFrequencyMhz}");

        return (clamped, adjustments);
    }

    public static bool TryNormalizeHexColor(string? raw, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            normalized = string.Empty;
            return false;
        }

        ReadOnlySpan<char> span = raw.AsSpan().Trim();
        if (span.Length == 7 && span[0] == '#')
        {
            span = span[1..];
        }
        else if (span.Length != 6)
        {
            normalized = string.Empty;
            return false;
        }

        for (int i = 0; i < 6; i++)
        {
            if (!char.IsAsciiHexDigit(span[i]))
            {
                normalized = string.Empty;
                return false;
            }
        }

        normalized = "#" + span.ToString().ToUpperInvariant();
        return true;
    }

    public static (int CoreMhz, int MemoryMhz, List<string> Adjustments) ClampGpuClockOffsets(
        int coreMhz,
        int memoryMhz,
        int? hwMinCore = null,
        int? hwMaxCore = null,
        int? hwMinMem = null,
        int? hwMaxMem = null)
    {
        int minCore = hwMinCore.HasValue ? Math.Max(MinGpuCoreOffsetMhz, hwMinCore.Value) : MinGpuCoreOffsetMhz;
        int maxCore = hwMaxCore.HasValue ? Math.Min(MaxGpuCoreOffsetMhz, hwMaxCore.Value) : MaxGpuCoreOffsetMhz;
        if (minCore > maxCore)
        {
            minCore = Math.Clamp(0, MinGpuCoreOffsetMhz, MaxGpuCoreOffsetMhz);
            maxCore = minCore;
        }

        int minMem = hwMinMem.HasValue ? Math.Max(MinGpuMemoryOffsetMhz, hwMinMem.Value) : MinGpuMemoryOffsetMhz;
        int maxMem = hwMaxMem.HasValue ? Math.Min(MaxGpuMemoryOffsetMhz, hwMaxMem.Value) : MaxGpuMemoryOffsetMhz;
        if (minMem > maxMem)
        {
            minMem = Math.Clamp(0, MinGpuMemoryOffsetMhz, MaxGpuMemoryOffsetMhz);
            maxMem = minMem;
        }

        var adjustments = new List<string>();
        int clampedCore = Math.Clamp(coreMhz, minCore, maxCore);
        int clampedMem = Math.Clamp(memoryMhz, minMem, maxMem);

        if (clampedCore != coreMhz)
        {
            adjustments.Add($"gpu_core_mhz clamped from {coreMhz} MHz to {clampedCore} MHz (allowed {minCore}..{maxCore} MHz)");
        }

        if (clampedMem != memoryMhz)
        {
            adjustments.Add($"gpu_memory_mhz clamped from {memoryMhz} MHz to {clampedMem} MHz (allowed {minMem}..{maxMem} MHz)");
        }

        return (clampedCore, clampedMem, adjustments);
    }
}
