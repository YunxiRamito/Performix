using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using PreySense.Core.Mcp;

namespace Performix.Mcp;

/// <summary>
/// Line-delimited JSON-RPC 2.0 MCP server operating over arbitrary <see cref="TextReader"/> /
/// <see cref="TextWriter"/> streams so both live stdio and in-memory unit tests share one path.
/// </summary>
public sealed class McpStdioServer
{
    public const string DefaultProtocolVersion = "2025-03-26";
    public const string ServerName = "performix";

    private static readonly HashSet<string> SupportedProtocolVersions = new(StringComparer.Ordinal)
    {
        "2024-11-05",
        "2025-03-26",
        "2025-06-18"
    };

    private static readonly JsonSerializerOptions RpcJsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly TextReader _input;
    private readonly TextWriter _output;
    private readonly IPerformixBridgeClient _bridge;
    private readonly string _serverVersion;
    private readonly TextWriter? _errorLog;

    public McpStdioServer(
        TextReader input,
        TextWriter output,
        IPerformixBridgeClient bridge,
        string serverVersion,
        TextWriter? errorLog = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(bridge);

        _input = input;
        _output = output;
        _bridge = bridge;
        _serverVersion = string.IsNullOrWhiteSpace(serverVersion) ? "0.0.0" : serverVersion.Trim();
        _errorLog = errorLog;
    }

    public async Task RunAsync(CancellationToken ct = default)
    {
        while (!ct.IsCancellationRequested)
        {
            string? line;
            try
            {
                line = await _input.ReadLineAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (line is null)
                break;

            if (string.IsNullOrWhiteSpace(line))
                continue;

            string? response = await HandleLineAsync(line, ct).ConfigureAwait(false);
            if (response is not null)
            {
                await _output.WriteAsync(response + "\n").ConfigureAwait(false);
                await _output.FlushAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Processes a single JSON-RPC 2.0 line and returns a compact single-line JSON-RPC response,
    /// or <c>null</c> for notifications that must not emit a response.
    /// </summary>
    public async Task<string?> HandleLineAsync(string line, CancellationToken ct = default)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line);
        }
        catch (JsonException ex)
        {
            return SerializeError(null, -32700, $"Parse error: {ex.Message}");
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return SerializeError(null, -32600, "Invalid Request: expected a JSON object.");

            bool hasId = root.TryGetProperty("id", out JsonElement idProp)
                && idProp.ValueKind != JsonValueKind.Undefined;
            JsonElement? requestId = hasId ? idProp.Clone() : null;

            if (!root.TryGetProperty("method", out JsonElement methodProp)
                || methodProp.ValueKind != JsonValueKind.String)
            {
                return hasId
                    ? SerializeError(requestId, -32600, "Invalid Request: 'method' must be a string.")
                    : null;
            }

            string method = methodProp.GetString() ?? string.Empty;

            // JSON-RPC 2.0 notifications have no id and must never produce a response.
            if (!hasId || string.Equals(method, "notifications/initialized", StringComparison.Ordinal))
                return null;

            JsonElement? parameters = root.TryGetProperty("params", out JsonElement paramsProp)
                && paramsProp.ValueKind != JsonValueKind.Undefined
                && paramsProp.ValueKind != JsonValueKind.Null
                    ? paramsProp.Clone()
                    : null;

            return method switch
            {
                "initialize" => HandleInitialize(requestId, parameters),
                "ping" => SerializeSuccess(requestId, new JsonObject()),
                "tools/list" => SerializeSuccess(requestId, new ToolsListResult(McpToolCatalog.All)),
                "tools/call" => await HandleToolsCallAsync(requestId, parameters, ct).ConfigureAwait(false),
                _ => SerializeError(requestId, -32601, $"Method not found: {method}")
            };
        }
    }

    private string HandleInitialize(JsonElement? requestId, JsonElement? parameters)
    {
        string protocolVersion = DefaultProtocolVersion;
        if (parameters is { ValueKind: JsonValueKind.Object } p
            && p.TryGetProperty("protocolVersion", out JsonElement verProp)
            && verProp.ValueKind == JsonValueKind.String)
        {
            string? requested = verProp.GetString();
            if (!string.IsNullOrEmpty(requested) && SupportedProtocolVersions.Contains(requested))
                protocolVersion = requested;
        }

        var result = new InitializeResult(
            ProtocolVersion: protocolVersion,
            Capabilities: new ServerCapabilities(new ToolsCapability(ListChanged: false)),
            ServerInfo: new ServerInfo(ServerName, _serverVersion));

        return SerializeSuccess(requestId, result);
    }

    private async Task<string> HandleToolsCallAsync(
        JsonElement? requestId,
        JsonElement? parameters,
        CancellationToken ct)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } p
            || !p.TryGetProperty("name", out JsonElement nameProp)
            || nameProp.ValueKind != JsonValueKind.String)
        {
            return SerializeError(requestId, -32602, "Invalid params: 'name' string is required.");
        }

        string toolName = nameProp.GetString() ?? string.Empty;
        if (!McpSafetyGuard.IsAllowedMethod(toolName))
        {
            return SerializeError(requestId, -32602, $"Unknown or disallowed tool: {toolName}");
        }

        JsonElement? arguments = null;
        if (p.TryGetProperty("arguments", out JsonElement argsProp)
            && argsProp.ValueKind != JsonValueKind.Undefined
            && argsProp.ValueKind != JsonValueKind.Null)
        {
            if (argsProp.ValueKind != JsonValueKind.Object)
            {
                return SerializeError(requestId, -32602, "Invalid params: 'arguments' must be a JSON object.");
            }
            arguments = argsProp.Clone();
        }

        McpBridgeResponse resp;
        try
        {
            resp = await _bridge.InvokeAsync(toolName, arguments, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _errorLog?.WriteLine($"[PerformixMcp] bridge call '{toolName}' failed: {ex.Message}");
            resp = new McpBridgeResponse(
                Id: string.Empty,
                Ok: false,
                Error: $"Internal bridge error: {ex.Message}",
                ErrorCode: "INTERNAL_ERROR");
        }

        string payloadJson;
        if (resp.Ok)
        {
            payloadJson = resp.Result is { ValueKind: not JsonValueKind.Undefined and not JsonValueKind.Null } resultEl
                ? resultEl.GetRawText()
                : "{\"ok\":true}";
        }
        else
        {
            var errorPayload = new ToolErrorPayload(
                Ok: false,
                Error: resp.Error ?? "Performix bridge command failed.",
                ErrorCode: resp.ErrorCode ?? "BRIDGE_ERROR",
                Details: resp.Result is { ValueKind: not JsonValueKind.Undefined and not JsonValueKind.Null } detailEl
                    ? detailEl
                    : null);
            payloadJson = JsonSerializer.Serialize(errorPayload, RpcJsonOptions);
        }

        var toolResult = new ToolCallResult(
            Content: [new ToolContentItem("text", payloadJson)],
            IsError: !resp.Ok);

        return SerializeSuccess(requestId, toolResult);
    }

    private static string SerializeSuccess<T>(JsonElement? id, T result) =>
        JsonSerializer.Serialize(new JsonRpcSuccessResponse<T>("2.0", id, result), RpcJsonOptions);

    private static string SerializeError(JsonElement? id, int code, string message) =>
        JsonSerializer.Serialize(new JsonRpcErrorResponse("2.0", id, new JsonRpcErrorObject(code, message)), RpcJsonOptions);

    private sealed record JsonRpcSuccessResponse<T>(
        [property: JsonPropertyName("jsonrpc")] string JsonRpc,
        [property: JsonPropertyName("id")] [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] JsonElement? Id,
        [property: JsonPropertyName("result")] [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] T Result);

    private sealed record JsonRpcErrorObject(
        [property: JsonPropertyName("code")] int Code,
        [property: JsonPropertyName("message")] string Message);

    private sealed record JsonRpcErrorResponse(
        [property: JsonPropertyName("jsonrpc")] string JsonRpc,
        [property: JsonPropertyName("id")] [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] JsonElement? Id,
        [property: JsonPropertyName("error")] JsonRpcErrorObject Error);

    private sealed record ToolsCapability(
        [property: JsonPropertyName("listChanged")] bool ListChanged);

    private sealed record ServerCapabilities(
        [property: JsonPropertyName("tools")] ToolsCapability Tools);

    private sealed record ServerInfo(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("version")] string Version);

    private sealed record InitializeResult(
        [property: JsonPropertyName("protocolVersion")] string ProtocolVersion,
        [property: JsonPropertyName("capabilities")] ServerCapabilities Capabilities,
        [property: JsonPropertyName("serverInfo")] ServerInfo ServerInfo);

    private sealed record ToolsListResult(
        [property: JsonPropertyName("tools")] IReadOnlyList<McpToolDefinition> Tools);

    private sealed record ToolContentItem(
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("text")] string Text);

    private sealed record ToolCallResult(
        [property: JsonPropertyName("content")] IReadOnlyList<ToolContentItem> Content,
        [property: JsonPropertyName("isError")] bool IsError);

    private sealed record ToolErrorPayload(
        [property: JsonPropertyName("ok")] bool Ok,
        [property: JsonPropertyName("error")] string Error,
        [property: JsonPropertyName("error_code")] string ErrorCode,
        [property: JsonPropertyName("details")] JsonElement? Details = null);
}
