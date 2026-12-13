using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PreySense.Core.Mcp;

namespace Performix.Mcp;

/// <summary>
/// Abstraction over the local Performix control bridge so <see cref="McpStdioServer"/>
/// can be unit-tested completely in memory without live Named Pipes.
/// </summary>
public interface IPerformixBridgeClient
{
    Task<McpBridgeResponse> InvokeAsync(string method, JsonElement? parameters, CancellationToken ct = default);
}

/// <summary>
/// Named Pipe client that sends one newline-delimited UTF-8 JSON <see cref="McpBridgeRequest"/>
/// per call to <c>\\.\pipe\performix_control_v1</c> and reads one <see cref="McpBridgeResponse"/>.
/// </summary>
public sealed class NamedPipePerformixBridgeClient : IPerformixBridgeClient
{
    private readonly string _pipeName;
    private readonly int _connectTimeoutMs;
    private readonly int _readTimeoutMs;

    public NamedPipePerformixBridgeClient(
        string pipeName = PerformixMcpProtocol.PipeName,
        int connectTimeoutMs = PerformixMcpProtocol.DefaultConnectTimeoutMs,
        int readTimeoutMs = PerformixMcpProtocol.DefaultReadTimeoutMs)
    {
        _pipeName = string.IsNullOrWhiteSpace(pipeName) ? PerformixMcpProtocol.PipeName : pipeName.Trim();
        _connectTimeoutMs = Math.Max(100, connectTimeoutMs);
        _readTimeoutMs = Math.Max(100, readTimeoutMs);
    }

    public async Task<McpBridgeResponse> InvokeAsync(
        string method,
        JsonElement? parameters,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);

        string requestId = Guid.NewGuid().ToString("N");
        JsonElement? safeParams = parameters is { ValueKind: not JsonValueKind.Undefined and not JsonValueKind.Null } p
            ? p
            : null;

        var request = new McpBridgeRequest(requestId, method, safeParams);
        string requestJson = JsonSerializer.Serialize(request, PerformixMcpProtocol.JsonOptions);
        byte[] requestBytes = Encoding.UTF8.GetBytes(requestJson + "\n");

        if (requestBytes.Length > PerformixMcpProtocol.MaxMessageBytes)
        {
            return new McpBridgeResponse(
                requestId,
                Ok: false,
                Error: $"Request payload exceeds maximum message size ({PerformixMcpProtocol.MaxMessageBytes} bytes).",
                ErrorCode: "PAYLOAD_TOO_LARGE");
        }

        try
        {
            // Do NOT pass PipeOptions.CurrentUserOnly here: Performix runs elevated (so Windows
            // may tag the pipe owner as BUILTIN\Administrators under split-token UAC), while this
            // process runs non-elevated (asInvoker). The server enforces the current-user-SID ACL.
            using var pipe = new NamedPipeClientStream(
                ".",
                _pipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous);

            await pipe.ConnectAsync(_connectTimeoutMs, ct).ConfigureAwait(false);

            using var ioCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            ioCts.CancelAfter(_readTimeoutMs);

            await pipe.WriteAsync(requestBytes, ioCts.Token).ConfigureAwait(false);
            await pipe.FlushAsync(ioCts.Token).ConfigureAwait(false);

            string? responseLine = await ReadBoundedLineAsync(pipe, PerformixMcpProtocol.MaxMessageBytes, ioCts.Token)
                .ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(responseLine))
            {
                return new McpBridgeResponse(
                    requestId,
                    Ok: false,
                    Error: "Performix closed the control pipe before returning a response. " +
                           "Make sure Performix is running and Settings -> General -> Local MCP Control is enabled.",
                    ErrorCode: "PERFORMIX_UNAVAILABLE");
            }

            var response = JsonSerializer.Deserialize<McpBridgeResponse>(responseLine, PerformixMcpProtocol.JsonOptions);
            if (response is null)
            {
                return new McpBridgeResponse(
                    requestId,
                    Ok: false,
                    Error: "Received an unreadable response from the Performix control pipe.",
                    ErrorCode: "PROTOCOL_ERROR");
            }

            return response;
        }
        catch (UnauthorizedAccessException)
        {
            return new McpBridgeResponse(
                requestId,
                Ok: false,
                Error: $"Access denied connecting to \\\\.\\pipe\\{_pipeName}. " +
                       "The Performix control pipe ACL restricts access to the current Windows user SID and Administrators; " +
                       "ensure your MCP client runs under the same Windows user account as Performix.",
                ErrorCode: "ACCESS_DENIED");
        }
        catch (InvalidDataException ex)
        {
            return new McpBridgeResponse(
                requestId,
                Ok: false,
                Error: ex.Message,
                ErrorCode: "PROTOCOL_ERROR");
        }
        catch (JsonException ex)
        {
            return new McpBridgeResponse(
                requestId,
                Ok: false,
                Error: $"Invalid JSON response from the Performix control pipe: {ex.Message}",
                ErrorCode: "PROTOCOL_ERROR");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new McpBridgeResponse(
                requestId,
                Ok: false,
                Error: $"Timed out waiting for Performix to respond after {_readTimeoutMs} ms. " +
                       "Make sure Performix is running and responsive, and Settings -> General -> Local MCP Control is enabled.",
                ErrorCode: "PERFORMIX_UNAVAILABLE");
        }
        catch (Exception ex) when (ex is TimeoutException or FileNotFoundException or IOException)
        {
            return new McpBridgeResponse(
                requestId,
                Ok: false,
                Error: $"Could not connect to Performix on \\\\.\\pipe\\{_pipeName} ({ex.GetType().Name}: {ex.Message}). " +
                       "Make sure Performix is running and Settings -> General -> Local MCP Control is enabled.",
                ErrorCode: "PERFORMIX_UNAVAILABLE");
        }
    }

    private static async Task<string?> ReadBoundedLineAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        byte[] buffer = new byte[4096];

        while (true)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (read == 0)
                break;

            int newlineIndex = Array.IndexOf(buffer, (byte)'\n', 0, read);
            int take = newlineIndex >= 0 ? newlineIndex : read;

            if (ms.Length + take > maxBytes)
            {
                throw new InvalidDataException(
                    $"Bridge response exceeded maximum message size ({maxBytes} bytes).");
            }

            if (take > 0)
                ms.Write(buffer, 0, take);

            if (newlineIndex >= 0)
                break;
        }

        if (ms.Length == 0)
            return null;

        byte[] bytes = ms.ToArray();
        int len = bytes.Length;
        if (len > 0 && bytes[len - 1] == (byte)'\r')
            len--;

        return Encoding.UTF8.GetString(bytes, 0, len);
    }
}
