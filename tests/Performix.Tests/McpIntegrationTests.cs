using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Performix.Mcp;
using PreySense.Core.Configuration;
using PreySense.Core.Mcp;
using PreySense.Core.Services;
using PreySense.Mode;

namespace PreySense.Tests;

[TestClass]
public sealed class McpIntegrationTests
{
    private string _tempDir = null!;
    private string _configPath = null!;

    [TestInitialize]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "PerformixMcpTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _configPath = Path.Combine(_tempDir, ConfigurationService.ConfigFileName);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [TestMethod]
    public void SafetyGuard_AllowsOnlyThe10DeclaredTools()
    {
        Assert.HasCount(10, McpToolCatalog.All);
        foreach (var tool in McpToolCatalog.All)
        {
            Assert.IsTrue(McpSafetyGuard.IsAllowedMethod(tool.Name), $"Tool {tool.Name} should be allowlisted.");
        }

        Assert.IsFalse(McpSafetyGuard.IsAllowedMethod("performix_set_gpu_mux"));
        Assert.IsFalse(McpSafetyGuard.IsAllowedMethod("performix_stop_oem_services"));
        Assert.IsFalse(McpSafetyGuard.IsAllowedMethod(""));
        Assert.IsFalse(McpSafetyGuard.IsAllowedMethod(null));
    }

    [TestMethod]
    public void SafetyGuard_ParsesPowerModesAndAliases()
    {
        Assert.IsTrue(McpSafetyGuard.TryParsePowerMode("eco", out byte eco, out string ecoName));
        Assert.AreEqual((byte)6, eco);
        Assert.AreEqual("Eco", ecoName);

        Assert.IsTrue(McpSafetyGuard.TryParsePowerMode("silent", out byte quiet, out string quietName));
        Assert.AreEqual((byte)0, quiet);
        Assert.AreEqual("Quiet", quietName);

        Assert.IsTrue(McpSafetyGuard.TryParsePowerMode("beast", out byte turbo, out string turboName));
        Assert.AreEqual((byte)5, turbo);
        Assert.AreEqual("Turbo", turboName);

        Assert.IsFalse(McpSafetyGuard.TryParsePowerMode("overdrive", out _, out _));
        Assert.IsFalse(McpSafetyGuard.TryParsePowerMode("", out _, out _));
    }

    [TestMethod]
    public void SafetyGuard_EnforcesHighTemperatureFanDutyFloor()
    {
        int[] temps = [30, 45, 55, 65, 75, 85, 92, 100];
        int[] duties = [0, 10, 20, 30, 40, 20, 30, 40];

        var (sanitizedTemps, sanitizedDuties, adjustments) = McpSafetyGuard.SanitizeFanCurve(temps, duties, "cpu");

        Assert.AreEqual(8, sanitizedTemps.Length);
        Assert.AreEqual(8, sanitizedDuties.Length);
        for (int i = 0; i < 8; i++)
        {
            if (sanitizedTemps[i] >= McpSafetyGuard.HighTempFloorCelsius)
            {
                Assert.IsTrue(
                    sanitizedDuties[i] >= McpSafetyGuard.HighTempMinDutyPercent,
                    $"Point {i} at {sanitizedTemps[i]}C must be >= {McpSafetyGuard.HighTempMinDutyPercent}%, got {sanitizedDuties[i]}%.");
            }
        }
        Assert.IsTrue(adjustments.Count >= 3, "Expected safety-floor adjustments for 85C/92C/100C points.");

        Assert.ThrowsExactly<ArgumentException>(() =>
            McpSafetyGuard.SanitizeFanCurve([40, 60, 80], [20, 40, 80], "cpu"));
    }

    [TestMethod]
    public void SafetyGuard_ClampsCpuScheduleAndGpuOffsetsAndNormalizesHexColors()
    {
        var rawCpu = new CpuScheduling.CpuScheduleValues(140, 12, -10, 200, -5, 12000);
        var (clampedCpu, cpuAdj) = McpSafetyGuard.SanitizeCpuSchedule(rawCpu, "ac");
        Assert.AreEqual(100, clampedCpu.MaxProcessorState);
        Assert.AreEqual(6, clampedCpu.BoostMode);
        Assert.AreEqual(0, clampedCpu.Epp);
        Assert.AreEqual(100, clampedCpu.CoreParkingMin);
        Assert.AreEqual(0, clampedCpu.CoreParkingMax);
        Assert.AreEqual(8000, clampedCpu.MaxFrequencyMhz);
        Assert.HasCount(6, cpuAdj);

        var (core, mem, gpuAdj) = McpSafetyGuard.ClampGpuClockOffsets(
            coreMhz: 400, memoryMhz: 1500,
            hwMinCore: 0, hwMaxCore: 250, hwMinMem: 0, hwMaxMem: 1000);
        Assert.AreEqual(250, core);
        Assert.AreEqual(1000, mem);
        Assert.HasCount(2, gpuAdj);

        Assert.IsTrue(McpSafetyGuard.TryNormalizeHexColor("3b82f6", out string norm1));
        Assert.AreEqual("#3B82F6", norm1);
        Assert.IsTrue(McpSafetyGuard.TryNormalizeHexColor(" #ff00aa ", out string norm2));
        Assert.AreEqual("#FF00AA", norm2);
        Assert.IsFalse(McpSafetyGuard.TryNormalizeHexColor("#GGG000", out _));
        Assert.IsFalse(McpSafetyGuard.TryNormalizeHexColor("#1234", out _));
    }

    [TestMethod]
    public void GeneralConfig_McpBridgeEnabled_DefaultsTrueAndPersists()
    {
        var fresh = new ConfigurationService(_configPath);
        Assert.IsTrue(fresh.GetSnapshot().General.McpBridgeEnabled);

        // Legacy file without McpBridgeEnabled must default to true.
        File.WriteAllText(_configPath, """{"SchemaVersion":2,"General":{"Language":"zh-CN"}}""");
        var legacy = new ConfigurationService(_configPath);
        Assert.IsTrue(legacy.GetSnapshot().General.McpBridgeEnabled);

        legacy.Update(cfg => cfg.General.McpBridgeEnabled = false);
        var reloaded = new ConfigurationService(_configPath);
        Assert.IsFalse(reloaded.GetSnapshot().General.McpBridgeEnabled);
    }

    [TestMethod]
    public async Task McpStdioServer_HandlesInitializePingToolsListAndToolsCall()
    {
        var fakeBridge = new FakeBridgeClient((method, args) =>
        {
            var payload = JsonSerializer.SerializeToElement(
                new { echoed_method = method, has_args = args.HasValue },
                PerformixMcpProtocol.JsonOptions);
            return new McpBridgeResponse("fake-1", Ok: true, Result: payload);
        });

        var server = new McpStdioServer(TextReader.Null, TextWriter.Null, fakeBridge, "0.1.0-alpha.4");

        // initialize
        string? initLine = await server.HandleLineAsync(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"test","version":"1.0"}}}""");
        Assert.IsNotNull(initLine);
        using (var doc = JsonDocument.Parse(initLine))
        {
            Assert.AreEqual("2025-03-26", doc.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());
            Assert.AreEqual("performix", doc.RootElement.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());
        }

        // notifications/initialized must emit NO response
        string? notif = await server.HandleLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        Assert.IsNull(notif);

        // ping
        string? pingLine = await server.HandleLineAsync("""{"jsonrpc":"2.0","id":2,"method":"ping"}""");
        Assert.IsNotNull(pingLine);
        using (var doc = JsonDocument.Parse(pingLine))
            Assert.AreEqual(JsonValueKind.Object, doc.RootElement.GetProperty("result").ValueKind);

        // tools/list returns all 10 tools
        string? listLine = await server.HandleLineAsync("""{"jsonrpc":"2.0","id":3,"method":"tools/list"}""");
        Assert.IsNotNull(listLine);
        using (var doc = JsonDocument.Parse(listLine))
            Assert.AreEqual(10, doc.RootElement.GetProperty("result").GetProperty("tools").GetArrayLength());

        // tools/call valid allowlisted tool
        string? callLine = await server.HandleLineAsync(
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"performix_get_telemetry","arguments":{}}}""");
        Assert.IsNotNull(callLine);
        using (var doc = JsonDocument.Parse(callLine))
        {
            Assert.IsFalse(doc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
            string text = doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
            StringAssert.Contains(text, "performix_get_telemetry");
        }

        // tools/call disallowed tool rejected with JSON-RPC -32602 without calling bridge
        int callsBefore = fakeBridge.CallCount;
        string? badToolLine = await server.HandleLineAsync(
            """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"performix_stop_oem_services","arguments":{}}}""");
        Assert.IsNotNull(badToolLine);
        using (var doc = JsonDocument.Parse(badToolLine))
            Assert.AreEqual(-32602, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        Assert.AreEqual(callsBefore, fakeBridge.CallCount);

        // Parse error -> -32700
        string? parseErr = await server.HandleLineAsync("{not json");
        Assert.IsNotNull(parseErr);
        using (var doc = JsonDocument.Parse(parseErr))
            Assert.AreEqual(-32700, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [TestMethod]
    public async Task NamedPipeBridge_RoundTripsMcpRequestAndBlocksDisallowedMethods()
    {
        string pipeName = "performix_mcp_test_" + Guid.NewGuid().ToString("N");
        int handlerCalls = 0;

        using var bridgeServer = new PerformixPipeBridgeServer(
            (req, _) =>
            {
                Interlocked.Increment(ref handlerCalls);
                var result = JsonSerializer.SerializeToElement(
                    new { method = req.Method, ok_from_pipe = true },
                    PerformixMcpProtocol.JsonOptions);
                return Task.FromResult(new McpBridgeResponse(req.Id, Ok: true, Result: result));
            },
            pipeName);

        bridgeServer.Start();
        await Task.Delay(50);

        var pipeClient = new NamedPipePerformixBridgeClient(pipeName, connectTimeoutMs: 2000, readTimeoutMs: 5000);
        var stdioServer = new McpStdioServer(TextReader.Null, TextWriter.Null, pipeClient, "0.1.0-alpha.4");

        // Valid round-trip through McpStdioServer -> NamedPipePerformixBridgeClient -> PerformixPipeBridgeServer
        string? reply = await stdioServer.HandleLineAsync(
            """{"jsonrpc":"2.0","id":"req-1","method":"tools/call","params":{"name":"performix_get_telemetry","arguments":{}}}""");
        Assert.IsNotNull(reply);
        using (var doc = JsonDocument.Parse(reply))
        {
            Assert.IsFalse(doc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
            string text = doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
            StringAssert.Contains(text, "\"ok_from_pipe\":true");
        }
        Assert.AreEqual(1, handlerCalls);

        // Direct disallowed method sent on pipe is rejected by PerformixPipeBridgeServer before handler runs.
        McpBridgeResponse blocked = await pipeClient.InvokeAsync("performix_set_gpu_mux", null);
        Assert.IsFalse(blocked.Ok);
        Assert.AreEqual("METHOD_NOT_ALLOWED", blocked.ErrorCode);
        Assert.AreEqual(1, handlerCalls);

        // After stopping the server, client maps unavailable pipe to PERFORMIX_UNAVAILABLE.
        bridgeServer.Stop();
        var fastClient = new NamedPipePerformixBridgeClient(pipeName, connectTimeoutMs: 200, readTimeoutMs: 500);
        McpBridgeResponse offline = await fastClient.InvokeAsync(PerformixMcpProtocol.Methods.GetTelemetry, null);
        Assert.IsFalse(offline.Ok);
        Assert.AreEqual("PERFORMIX_UNAVAILABLE", offline.ErrorCode);
    }

    [TestMethod]
    public async Task NamedPipeBridge_PreservesResponsesLargerThanKernelBuffer()
    {
        string pipeName = "performix_mcp_large_" + Guid.NewGuid().ToString("N");
        string largePadding = new('A', 24_000);

        using var bridgeServer = new PerformixPipeBridgeServer(
            (req, _) =>
            {
                var result = JsonSerializer.SerializeToElement(
                    new { method = req.Method, payload = largePadding },
                    PerformixMcpProtocol.JsonOptions);
                return Task.FromResult(new McpBridgeResponse(req.Id, Ok: true, Result: result));
            },
            pipeName);

        bridgeServer.Start();
        await Task.Delay(50);

        var pipeClient = new NamedPipePerformixBridgeClient(pipeName, connectTimeoutMs: 2000, readTimeoutMs: 5000);
        McpBridgeResponse resp = await pipeClient.InvokeAsync(PerformixMcpProtocol.Methods.GetProfiles, null);
        Assert.IsTrue(resp.Ok, resp.Error);
        Assert.IsNotNull(resp.Result);
        Assert.AreEqual(largePadding, resp.Result.Value.GetProperty("payload").GetString());
    }

    private sealed class FakeBridgeClient(Func<string, JsonElement?, McpBridgeResponse> responder) : IPerformixBridgeClient
    {
        public int CallCount { get; private set; }

        public Task<McpBridgeResponse> InvokeAsync(string method, JsonElement? parameters, CancellationToken ct = default)
        {
            CallCount++;
            return Task.FromResult(responder(method, parameters));
        }
    }
}

[TestClass]
[DoNotParallelize]
public sealed class TelemetryCoordinatorOnDemandTests
{
    [TestCleanup]
    public void Cleanup() => TelemetryCoordinator.Reset();

    [TestMethod]
    public void SampleOnDemand_ReturnsLiveSnapshotWithoutActivatingDemandMask()
    {
        TelemetryCoordinator.Reset();
        int sampleCount = 0;
        TelemetryCoordinator.ConfigureMetricSampler((metrics, fanOnly) =>
        {
            sampleCount++;
            Assert.IsFalse(fanOnly);
            Assert.IsTrue((metrics & TelemetryMetrics.Temperatures) != 0);
            return TelemetrySnapshot.Empty with
            {
                TimestampTicks = Stopwatch.GetTimestamp(),
                CpuTemp = 61,
                GpuTemp = 48,
                CpuRpm = 2400,
                IsValid = true
            };
        });

        Assert.IsFalse(TelemetryCoordinator.HasActiveDemand);
        Assert.AreEqual(TelemetryDemand.None, TelemetryCoordinator.ActiveDemand);

        TelemetrySnapshot snap = TelemetryCoordinator.SampleOnDemand(TelemetryMetrics.Hardware);

        Assert.AreEqual(1, sampleCount);
        Assert.IsTrue(snap.IsValid);
        Assert.AreEqual(61, snap.CpuTemp);
        Assert.AreEqual(48, snap.GpuTemp);
        Assert.AreEqual(2400, snap.CpuRpm);
        Assert.IsFalse(TelemetryCoordinator.HasActiveDemand);
        Assert.AreEqual(TelemetryDemand.None, TelemetryCoordinator.ActiveDemand);
    }
}
