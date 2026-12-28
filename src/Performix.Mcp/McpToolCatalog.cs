using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using PreySense.Core.Mcp;

namespace Performix.Mcp;

public sealed record McpToolAnnotations(
    [property: JsonPropertyName("title")] string? Title = null,
    [property: JsonPropertyName("readOnlyHint")] bool? ReadOnlyHint = null,
    [property: JsonPropertyName("destructiveHint")] bool? DestructiveHint = null,
    [property: JsonPropertyName("idempotentHint")] bool? IdempotentHint = null,
    [property: JsonPropertyName("openWorldHint")] bool? OpenWorldHint = null);

public sealed record McpToolDefinition(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("inputSchema")] JsonObject InputSchema,
    [property: JsonPropertyName("annotations")] McpToolAnnotations Annotations);

/// <summary>
/// Static catalog of the 10 allowlisted MCP tools exposed by Performix.
/// </summary>
public static class McpToolCatalog
{
    private static readonly IReadOnlyList<McpToolDefinition> Tools = BuildTools();
    private static readonly Dictionary<string, McpToolDefinition> ByName = BuildIndex(Tools);

    public static IReadOnlyList<McpToolDefinition> All => Tools;

    public static bool TryGetTool(string? name, out McpToolDefinition? tool)
    {
        if (string.IsNullOrEmpty(name))
        {
            tool = null;
            return false;
        }

        return ByName.TryGetValue(name, out tool);
    }

    private static Dictionary<string, McpToolDefinition> BuildIndex(IReadOnlyList<McpToolDefinition> tools)
    {
        var map = new Dictionary<string, McpToolDefinition>(tools.Count, StringComparer.Ordinal);
        foreach (var tool in tools)
            map[tool.Name] = tool;
        return map;
    }

    private static IReadOnlyList<McpToolDefinition> BuildTools() =>
    [
        new McpToolDefinition(
            Name: PerformixMcpProtocol.Methods.GetTelemetry,
            Description: "Read live Performix hardware telemetry: CPU/GPU temperatures, usage, clocks, fan RPM, active power mode, AC/battery status, display refresh rate, and keyboard lighting state.",
            InputSchema: ObjectSchema(new JsonObject()),
            Annotations: new McpToolAnnotations(
                Title: "Get Live Telemetry",
                ReadOnlyHint: true,
                DestructiveHint: false,
                IdempotentHint: true,
                OpenWorldHint: false)),

        new McpToolDefinition(
            Name: PerformixMcpProtocol.Methods.GetProfiles,
            Description: "Read saved Performix profiles: CPU schedules, fan curves, foreground process bindings, GPU clock offsets, lighting configuration, and supported display refresh rates. Pass an optional mode filter to inspect a single mode.",
            InputSchema: ObjectSchema(new JsonObject
            {
                ["mode"] = PowerModeSchema("Optional power mode filter (eco, quiet, balanced, performance, turbo).")
            }),
            Annotations: new McpToolAnnotations(
                Title: "Get Saved Profiles",
                ReadOnlyHint: true,
                DestructiveHint: false,
                IdempotentHint: true,
                OpenWorldHint: false)),

        new McpToolDefinition(
            Name: PerformixMcpProtocol.Methods.SetPowerMode,
            Description: "Switch the active Performix operating power mode (eco, quiet, balanced, performance, or turbo). Set dry_run=true to validate without applying.",
            InputSchema: ObjectSchema(
                new JsonObject
                {
                    ["mode"] = PowerModeSchema("Target operating power mode."),
                    ["dry_run"] = BoolSchema("Validate and preview the change without applying it.", defaultValue: false)
                },
                required: ["mode"]),
            Annotations: new McpToolAnnotations(
                Title: "Set Power Mode",
                ReadOnlyHint: false,
                DestructiveHint: false,
                IdempotentHint: true,
                OpenWorldHint: false)),

        new McpToolDefinition(
            Name: PerformixMcpProtocol.Methods.SetCpuSchedule,
            Description: "Update saved Windows SUB_PROCESSOR CPU scheduling values (AC and/or DC) for a power mode and optionally apply them immediately. Out-of-range values are clamped automatically.",
            InputSchema: ObjectSchema(
                new JsonObject
                {
                    ["mode"] = PowerModeSchema("Target power mode whose CPU schedule will be updated."),
                    ["ac"] = CpuScheduleSideSchema("AC power CPU scheduling values."),
                    ["dc"] = CpuScheduleSideSchema("DC (battery) CPU scheduling values."),
                    ["apply_now"] = BoolSchema("Apply immediately to the active Windows power scheme.", defaultValue: true),
                    ["dry_run"] = BoolSchema("Validate and return clamped values without saving or applying.", defaultValue: false)
                },
                required: ["mode"]),
            Annotations: new McpToolAnnotations(
                Title: "Set CPU Schedule",
                ReadOnlyHint: false,
                DestructiveHint: false,
                IdempotentHint: true,
                OpenWorldHint: false)),

        new McpToolDefinition(
            Name: PerformixMcpProtocol.Methods.ResetCpuSchedule,
            Description: "Clear saved CPU schedules for all modes and restore captured Windows settings. Keep current values where the baseline is missing.",
            InputSchema: ObjectSchema(new JsonObject
            {
                ["dry_run"] = BoolSchema("Preview the reset without modifying saved config or applying to Windows.", defaultValue: false)
            }),
            Annotations: new McpToolAnnotations(
                Title: "Reset CPU Schedules",
                ReadOnlyHint: false,
                DestructiveHint: true,
                IdempotentHint: true,
                OpenWorldHint: false)),

        new McpToolDefinition(
            Name: PerformixMcpProtocol.Methods.SetFanCurve,
            Description: "Configure fan control mode, 8-point continuous CPU/GPU fan curves, ramp rates, hysteresis, and predictive/closed-loop scheduler options for a power mode. High-temperature safety floor is automatically enforced: any point at >=85°C is raised to >=65% fan duty.",
            InputSchema: ObjectSchema(
                new JsonObject
                {
                    ["mode"] = PowerModeSchema("Target power mode."),
                    ["control_mode"] = EnumStringSchema(
                        ["auto", "max", "custom", "curve"],
                        "Fan control mode (auto, max, custom, or curve)."),
                    ["cpu_temps"] = IntArraySchema(8, 8, 20, 110, "8 strictly increasing CPU temperatures in °C (20-110)."),
                    ["cpu_duties"] = IntArraySchema(8, 8, 0, 100, "8 CPU fan duty percentages (0-100). Points >=85°C are raised to >=65%."),
                    ["gpu_temps"] = IntArraySchema(8, 8, 20, 110, "8 strictly increasing GPU temperatures in °C (20-110)."),
                    ["gpu_duties"] = IntArraySchema(8, 8, 0, 100, "8 GPU fan duty percentages (0-100). Points >=85°C are raised to >=65%."),
                    ["ramp_up_percent_per_second"] = IntSchema(1, 50, "Maximum fan duty rise per second (1-50)."),
                    ["ramp_down_percent_per_second"] = IntSchema(1, 50, "Maximum fan duty fall per second (1-50)."),
                    ["hysteresis_celsius"] = IntSchema(0, 5, "Temperature hysteresis band in °C (0-5)."),
                    ["predictive_enabled"] = BoolSchema("Enable load-based predictive fan lead."),
                    ["predictive_load_percent"] = IntSchema(0, 100, "CPU/GPU load threshold (%) that triggers predictive lead."),
                    ["predictive_lead_celsius"] = IntSchema(0, 15, "Temperature anticipation (°C) added under high load."),
                    ["closed_loop_enabled"] = BoolSchema("Enable closed-loop RPM feedback trim."),
                    ["closed_loop_trim_percent"] = IntSchema(0, 15, "Maximum closed-loop duty trim percentage (0-15)."),
                    ["apply_now"] = BoolSchema("Apply immediately if this mode is active.", defaultValue: true),
                    ["dry_run"] = BoolSchema("Validate, normalize, and preview safety floor adjustments without saving or applying.", defaultValue: false)
                },
                required: ["mode"]),
            Annotations: new McpToolAnnotations(
                Title: "Set Fan Curve",
                ReadOnlyHint: false,
                DestructiveHint: false,
                IdempotentHint: true,
                OpenWorldHint: false)),

        new McpToolDefinition(
            Name: PerformixMcpProtocol.Methods.SetForegroundBindings,
            Description: "Configure per-process foreground bindings that activate a power mode's fan curve whenever a matching executable (e.g., game.exe) is in the foreground.",
            InputSchema: ObjectSchema(
                new JsonObject
                {
                    ["bindings"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "List of foreground process-to-mode bindings.",
                        ["items"] = ObjectSchema(
                            new JsonObject
                            {
                                ["process"] = new JsonObject
                                {
                                    ["type"] = "string",
                                    ["minLength"] = 1,
                                    ["description"] = "Executable filename without path (e.g., game.exe)."
                                },
                                ["mode"] = PowerModeSchema("Operating mode to activate for this process.")
                            },
                            required: ["process", "mode"])
                    },
                    ["merge"] = BoolSchema("When true, merge into existing bindings instead of replacing the entire list.", defaultValue: false),
                    ["dry_run"] = BoolSchema("Validate and preview resulting bindings without saving.", defaultValue: false)
                },
                required: ["bindings"]),
            Annotations: new McpToolAnnotations(
                Title: "Set Foreground Bindings",
                ReadOnlyHint: false,
                DestructiveHint: false,
                IdempotentHint: true,
                OpenWorldHint: false)),

        new McpToolDefinition(
            Name: PerformixMcpProtocol.Methods.SetGpuClockOffset,
            Description: "Set NVIDIA GPU clock offsets for one power mode. Reset clears only the specified or active profile unless all_modes=true. Use dry_run to preview the scope and live GPU action.",
            InputSchema: ObjectSchema(new JsonObject
            {
                ["mode"] = PowerModeSchema("Optional target mode; defaults to the active power mode."),
                ["core_mhz"] = IntSchema(
                    McpSafetyGuard.MinGpuCoreOffsetMhz,
                    McpSafetyGuard.MaxGpuCoreOffsetMhz,
                    "GPU core clock offset in MHz (-200 to 500). Required unless reset=true."),
                ["memory_mhz"] = IntSchema(
                    McpSafetyGuard.MinGpuMemoryOffsetMhz,
                    McpSafetyGuard.MaxGpuMemoryOffsetMhz,
                    "GPU memory clock offset in MHz (-500 to 3000). Required unless reset=true."),
                ["reset"] = BoolSchema("Clear saved offsets for the target mode. If applied now, also set the GPU to 0/0 MHz. Omit core_mhz and memory_mhz.", defaultValue: false),
                ["all_modes"] = BoolSchema("Clear all five profiles. Requires reset=true and no mode.", defaultValue: false),
                ["apply_now"] = BoolSchema("Write the live GPU as well. Defaults to true for the active mode or all_modes, false for an inactive mode."),
                ["dry_run"] = BoolSchema("Preview the affected modes and live action without writing to the GPU or profiles.", defaultValue: false)
            }),
            Annotations: new McpToolAnnotations(
                Title: "Set GPU Clock Offset",
                ReadOnlyHint: false,
                DestructiveHint: true,
                IdempotentHint: true,
                OpenWorldHint: false)),

        new McpToolDefinition(
            Name: PerformixMcpProtocol.Methods.SetDisplay,
            Description: "Adjust primary display refresh rate (Hz) and/or toggle automatic refresh-rate lowering on battery.",
            InputSchema: ObjectSchema(new JsonObject
            {
                ["refresh_rate_hz"] = IntSchema(30, 480, "Target display refresh rate in Hz (must be supported by the panel)."),
                ["auto_refresh_rate"] = BoolSchema("Automatically lower refresh rate when running on battery."),
                ["dry_run"] = BoolSchema("Validate without switching display mode or saving settings.", defaultValue: false)
            }),
            Annotations: new McpToolAnnotations(
                Title: "Set Display Settings",
                ReadOnlyHint: false,
                DestructiveHint: false,
                IdempotentHint: true,
                OpenWorldHint: false)),

        new McpToolDefinition(
            Name: PerformixMcpProtocol.Methods.SetLighting,
            Description: "Control keyboard RGB lighting: brightness, hardware or dynamic effect (\"HW:0\"..\"HW:7\" or \"DYN:...\"), preset theme, primary or 4-zone hex colors, zone sync, animation speed, and backlight timeout.",
            InputSchema: ObjectSchema(new JsonObject
            {
                ["brightness"] = IntSchema(0, 100, "Keyboard backlight brightness percentage (0-100)."),
                ["effect"] = new JsonObject
                {
                    ["type"] = "string",
                    ["description"] = "Lighting effect tag (e.g., \"HW:0\"..\"HW:7\" for hardware patterns or \"DYN:...\" for dynamic effects)."
                },
                ["preset"] = new JsonObject
                {
                    ["type"] = "string",
                    ["description"] = "Named lighting preset theme."
                },
                ["color_hex"] = HexColorSchema("Primary RGB color in #RRGGBB or RRGGBB hex format."),
                ["zone_colors"] = new JsonObject
                {
                    ["type"] = "array",
                    ["minItems"] = 4,
                    ["maxItems"] = 4,
                    ["description"] = "4 keyboard zone RGB colors in #RRGGBB hex format.",
                    ["items"] = HexColorSchema("Zone RGB color in #RRGGBB hex format.")
                },
                ["sync_zones"] = BoolSchema("Sync all 4 keyboard lighting zones to the same color."),
                ["speed"] = IntSchema(0, 100, "Animation speed percentage (0-100)."),
                ["timeout_seconds"] = IntSchema(0, 120, "Keyboard backlight auto-off timeout in seconds (0-120)."),
                ["dry_run"] = BoolSchema("Validate colors and parameters without writing to hardware or saving.", defaultValue: false)
            }),
            Annotations: new McpToolAnnotations(
                Title: "Set Keyboard Lighting",
                ReadOnlyHint: false,
                DestructiveHint: false,
                IdempotentHint: true,
                OpenWorldHint: false))
    ];

    private static JsonObject ObjectSchema(JsonObject properties, string[]? required = null)
    {
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["additionalProperties"] = false
        };

        if (required is { Length: > 0 })
        {
            var reqArray = new JsonArray();
            foreach (string field in required)
                reqArray.Add(field);
            schema["required"] = reqArray;
        }

        return schema;
    }

    private static JsonObject PowerModeSchema(string description) =>
        EnumStringSchema(["eco", "quiet", "balanced", "performance", "turbo"], description);

    private static JsonObject EnumStringSchema(string[] values, string description)
    {
        var enumArr = new JsonArray();
        foreach (string v in values)
            enumArr.Add(v);

        return new JsonObject
        {
            ["type"] = "string",
            ["enum"] = enumArr,
            ["description"] = description
        };
    }

    private static JsonObject BoolSchema(string description, bool? defaultValue = null)
    {
        var obj = new JsonObject
        {
            ["type"] = "boolean",
            ["description"] = description
        };
        if (defaultValue.HasValue)
            obj["default"] = defaultValue.Value;
        return obj;
    }

    private static JsonObject IntSchema(int min, int max, string description) => new()
    {
        ["type"] = "integer",
        ["minimum"] = min,
        ["maximum"] = max,
        ["description"] = description
    };

    private static JsonObject IntArraySchema(int minItems, int maxItems, int itemMin, int itemMax, string description) => new()
    {
        ["type"] = "array",
        ["minItems"] = minItems,
        ["maxItems"] = maxItems,
        ["description"] = description,
        ["items"] = new JsonObject
        {
            ["type"] = "integer",
            ["minimum"] = itemMin,
            ["maximum"] = itemMax
        }
    };

    private static JsonObject HexColorSchema(string description) => new()
    {
        ["type"] = "string",
        ["pattern"] = "^#?[0-9A-Fa-f]{6}$",
        ["description"] = description
    };

    private static JsonObject CpuScheduleSideSchema(string description)
    {
        var obj = ObjectSchema(new JsonObject
        {
            ["max_processor_state"] = IntSchema(0, 100, "Maximum processor state percent (0-100)."),
            ["boost_mode"] = IntSchema(0, 6, "Windows PERFBOOSTMODE (0 Disabled .. 6 Efficient Aggressive At Guaranteed)."),
            ["epp"] = IntSchema(0, 100, "Energy Performance Preference (0 max performance .. 100 max efficiency)."),
            ["core_parking_min"] = IntSchema(0, 100, "Minimum unparked cores percent (0-100)."),
            ["core_parking_max"] = IntSchema(0, 100, "Maximum unparked cores percent (0-100)."),
            ["max_frequency_mhz"] = IntSchema(0, 8000, "Maximum processor frequency in MHz (0 = uncapped, max 8000).")
        });
        obj["description"] = description;
        return obj;
    }
}
