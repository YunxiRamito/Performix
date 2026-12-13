using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PreySense.Core.Mcp;

/// <summary>
/// ACL-hardened local Named Pipe server for the Performix MCP control bridge.
/// Accepts newline-delimited UTF-8 JSON <see cref="McpBridgeRequest"/> lines, verifies the
/// method against <see cref="McpSafetyGuard"/>, dispatches to the injected handler, and
/// replies with a single-line <see cref="McpBridgeResponse"/>.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class PerformixPipeBridgeServer : IDisposable
{
    private const int MaxServerInstances = 4;

    private readonly Func<McpBridgeRequest, CancellationToken, Task<McpBridgeResponse>> _handler;
    private readonly string _pipeName;
    private readonly Action<string>? _log;
    private readonly PipeSecurity _pipeSecurity;
    private readonly object _lifecycleLock = new();
    private readonly SemaphoreSlim _concurrencyGate = new(MaxServerInstances, MaxServerInstances);

    private CancellationTokenSource? _cts;
    private Task? _acceptLoopTask;
    private bool _disposed;

    public PerformixPipeBridgeServer(
        Func<McpBridgeRequest, CancellationToken, Task<McpBridgeResponse>> handler,
        string pipeName = PerformixMcpProtocol.PipeName,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _handler = handler;
        _pipeName = string.IsNullOrWhiteSpace(pipeName) ? PerformixMcpProtocol.PipeName : pipeName.Trim();
        _log = log;
        _pipeSecurity = BuildPipeSecurity();
    }

    public string PipeName => _pipeName;

    public bool IsRunning
    {
        get
        {
            lock (_lifecycleLock)
            {
                return !_disposed && _cts is { IsCancellationRequested: false };
            }
        }
    }

    /// <summary>
    /// Builds a protected DACL restricting pipe access strictly to the current Windows user SID
    /// and local Administrators, while explicitly denying remote SMB network clients.
    /// Deliberately omits any SACL/mandatory label so Windows applies the default Medium IL,
    /// allowing non-elevated <c>asInvoker</c> processes of the same user to talk to an elevated
    /// <c>Performix.exe</c> while Low-IL/AppContainer and other users remain blocked.
    /// </summary>
    internal static PipeSecurity BuildPipeSecurity()
    {
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

        // Explicitly block remote SMB logon sessions even if authenticating as the same user.
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Deny));

        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is { } currentUserSid)
        {
            security.AddAccessRule(new PipeAccessRule(
                currentUserSid,
                PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance,
                AccessControlType.Allow));
        }

        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        return security;
    }

    public void Start()
    {
        lock (_lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_cts is { IsCancellationRequested: false })
                return;

            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;
            _acceptLoopTask = Task.Run(() => AcceptLoopAsync(token), CancellationToken.None);
            _log?.Invoke($"bridge server started on \\\\.\\pipe\\{_pipeName}");
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        Task? loopTask;
        lock (_lifecycleLock)
        {
            cts = _cts;
            loopTask = _acceptLoopTask;
            _cts = null;
            _acceptLoopTask = null;
        }

        if (cts is null)
            return;

        try { cts.Cancel(); }
        catch { }

        if (loopTask is not null)
        {
            try { loopTask.Wait(TimeSpan.FromSeconds(2)); }
            catch { }
        }

        try { cts.Dispose(); }
        catch { }

        _log?.Invoke($"bridge server stopped on \\\\.\\pipe\\{_pipeName}");
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = NamedPipeServerStreamAcl.Create(
                    _pipeName,
                    PipeDirection.InOut,
                    MaxServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    inBufferSize: 65536,
                    outBufferSize: 65536,
                    pipeSecurity: _pipeSecurity);

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                server?.Dispose();
                break;
            }
            catch (Exception ex)
            {
                server?.Dispose();
                _log?.Invoke($"accept failed on \\\\.\\pipe\\{_pipeName}: {ex.GetType().Name}: {ex.Message}");
                try { await Task.Delay(250, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                continue;
            }

            NamedPipeServerStream connectedPipe = server;
            _ = Task.Run(() => HandleConnectionAsync(connectedPipe, ct), CancellationToken.None);
        }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        bool acquired = false;
        try
        {
            await _concurrencyGate.WaitAsync(ct).ConfigureAwait(false);
            acquired = true;

            using var ioCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            ioCts.CancelAfter(PerformixMcpProtocol.DefaultReadTimeoutMs);

            McpBridgeResponse response;
            try
            {
                string? requestLine = await ReadBoundedLineAsync(pipe, PerformixMcpProtocol.MaxMessageBytes, ioCts.Token)
                    .ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(requestLine))
                    return;

                McpBridgeRequest? request;
                try
                {
                    request = JsonSerializer.Deserialize<McpBridgeRequest>(requestLine, PerformixMcpProtocol.JsonOptions);
                }
                catch (JsonException ex)
                {
                    response = new McpBridgeResponse(
                        string.Empty,
                        Ok: false,
                        Error: $"Invalid JSON request: {ex.Message}",
                        ErrorCode: "INVALID_JSON");
                    await WriteResponseAsync(pipe, response, ioCts.Token).ConfigureAwait(false);
                    return;
                }

                if (request is null || string.IsNullOrWhiteSpace(request.Method))
                {
                    response = new McpBridgeResponse(
                        request?.Id ?? string.Empty,
                        Ok: false,
                        Error: "Request must include a non-empty 'method'.",
                        ErrorCode: "INVALID_REQUEST");
                    await WriteResponseAsync(pipe, response, ioCts.Token).ConfigureAwait(false);
                    return;
                }

                string requestId = request.Id ?? string.Empty;
                if (!McpSafetyGuard.IsAllowedMethod(request.Method))
                {
                    response = new McpBridgeResponse(
                        requestId,
                        Ok: false,
                        Error: $"Method '{request.Method}' is not allowlisted.",
                        ErrorCode: "METHOD_NOT_ALLOWED");
                    await WriteResponseAsync(pipe, response, ioCts.Token).ConfigureAwait(false);
                    return;
                }

                try
                {
                    response = await _handler(request, ioCts.Token).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(response.Id) && !string.IsNullOrEmpty(requestId))
                        response = response with { Id = requestId };
                }
                catch (ArgumentException ex)
                {
                    response = new McpBridgeResponse(requestId, Ok: false, Error: ex.Message, ErrorCode: "INVALID_PARAMS");
                }
                catch (InvalidOperationException ex)
                {
                    response = new McpBridgeResponse(requestId, Ok: false, Error: ex.Message, ErrorCode: "OPERATION_FAILED");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _log?.Invoke($"handler error for '{request.Method}': {ex.GetType().Name}: {ex.Message}");
                    response = new McpBridgeResponse(requestId, Ok: false, Error: ex.Message, ErrorCode: "INTERNAL_ERROR");
                }
            }
            catch (InvalidDataException ex)
            {
                response = new McpBridgeResponse(string.Empty, Ok: false, Error: ex.Message, ErrorCode: "PAYLOAD_TOO_LARGE");
            }

            await WriteResponseAsync(pipe, response, ioCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Shutdown or per-request timeout.
        }
        catch (IOException)
        {
            // Client disconnected early.
        }
        catch (Exception ex)
        {
            _log?.Invoke($"connection error: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            if (acquired)
            {
                try { _concurrencyGate.Release(); }
                catch { }
            }

            try
            {
                if (pipe.IsConnected)
                    pipe.Disconnect();
            }
            catch { }

            try { pipe.Dispose(); }
            catch { }
        }
    }

    private static async Task WriteResponseAsync(NamedPipeServerStream pipe, McpBridgeResponse response, CancellationToken ct)
    {
        string json = JsonSerializer.Serialize(response, PerformixMcpProtocol.JsonOptions);
        byte[] bytes = Encoding.UTF8.GetBytes(json + "\n");
        if (bytes.Length > PerformixMcpProtocol.MaxMessageBytes)
        {
            var fallback = new McpBridgeResponse(
                response.Id,
                Ok: false,
                Error: $"Response payload exceeded maximum message size ({PerformixMcpProtocol.MaxMessageBytes} bytes).",
                ErrorCode: "PAYLOAD_TOO_LARGE");
            bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(fallback, PerformixMcpProtocol.JsonOptions) + "\n");
        }

        await pipe.WriteAsync(bytes, ct).ConfigureAwait(false);
        await pipe.FlushAsync(ct).ConfigureAwait(false);
        // Wait for the client to read all buffered bytes before Disconnect() tears down the pipe;
        // without WaitForPipeDrain(), responses larger than the kernel pipe buffer get truncated.
        using var cancelReg = ct.Register(() =>
        {
            try { pipe.Dispose(); }
            catch { }
        });
        try
        {
            await Task.Run(pipe.WaitForPipeDrain, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Client already consumed the payload and closed its handle, or timeout disposed the pipe.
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
                    $"Bridge request exceeded maximum message size ({maxBytes} bytes).");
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

    public void Dispose()
    {
        lock (_lifecycleLock)
        {
            if (_disposed)
                return;
            _disposed = true;
        }

        Stop();
        _concurrencyGate.Dispose();
    }
}
