using System.Text.Json;
using System.Text.Json.Serialization;

namespace PreySense.Core.Mcp;

/// <summary>
/// Wire contract shared between the elevated Performix Named Pipe bridge server and the
/// non-elevated <c>PerformixMcp.exe</c> stdio MCP server.
/// Messages are newline-delimited UTF-8 JSON (one request and one response per connection).
/// </summary>
public static class PerformixMcpProtocol
{
    public const string PipeName = "performix_control_v1";
    public const int MaxMessageBytes = 256 * 1024;
    public const int DefaultConnectTimeoutMs = 2000;
    public const int DefaultReadTimeoutMs = 15000;

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Allowlisted MCP tool / bridge method names.</summary>
    public static class Methods
    {
        public const string GetTelemetry = "performix_get_telemetry";
        public const string GetProfiles = "performix_get_profiles";
        public const string SetPowerMode = "performix_set_power_mode";
        public const string SetCpuSchedule = "performix_set_cpu_schedule";
        public const string ResetCpuSchedule = "performix_reset_cpu_schedule";
        public const string SetFanCurve = "performix_set_fan_curve";
        public const string SetForegroundBindings = "performix_set_foreground_bindings";
        public const string SetGpuClockOffset = "performix_set_gpu_clock_offset";
        public const string SetDisplay = "performix_set_display";
        public const string SetLighting = "performix_set_lighting";
    }
}

public sealed record McpBridgeRequest(
    string Id,
    string Method,
    JsonElement? Params = null);

public sealed record McpBridgeResponse(
    string Id,
    bool Ok,
    JsonElement? Result = null,
    string? Error = null,
    string? ErrorCode = null);
