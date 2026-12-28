using System.IO.Pipes;
using PreySense.Core.Hardware;

namespace PreySense.Tests;

[TestClass]
public sealed class AcerPipeTransportTests
{
    [TestMethod]
    public void TrySetPowerMode_MissingServerAllowsWmiBeforeAnyWrite()
    {
        var source = new AcerPipeSensorSource($"Performix-test-{Guid.NewGuid():N}", connectTimeoutMs: 50);
        Assert.IsFalse(source.TrySetPowerMode(4, out string status, out bool allowWmiFallback), status);
        Assert.IsTrue(allowWmiFallback, status);
    }

    [TestMethod]
    public async Task TrySetPowerMode_BusyDuringUnconfirmedSwitchDoesNotAllowAnotherWriter()
    {
        string name = $"Performix-test-{Guid.NewGuid():N}";
        var source = new AcerPipeSensorSource(name, connectTimeoutMs: 50);
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        CancellationToken token = watchdog.Token;
        using var setter = CreateServer(name);
        Task<bool> first = Task.Run(() => source.TrySetPowerMode(4, out _));
        await ExpectRequestAsync(setter, [32, 0, 1, 8, 0, 0, 0, 11, 4, 0, 0, 0, 0, 0, 0], token);

        // Leave both replies pending. The first switch owns the gate across its
        // two exchange deadlines, longer than the second caller can wait for it.
        using var getter = CreateServer(name);
        var second = Task.Run(() =>
        {
            bool success = source.TrySetPowerMode(1, out string status, out bool fallback);
            return (success, status, fallback);
        });
        await ExpectRequestAsync(getter, [33, 0, 1, 4, 0, 0, 0, 11, 0, 0, 0], token);
        var result = await second.WaitAsync(token);
        getter.Disconnect();
        Assert.IsFalse(await first.WaitAsync(token));
        Assert.IsFalse(result.success, result.status);
        Assert.IsFalse(result.fallback, result.status);
        StringAssert.Contains(result.status, "busy");
    }

    [TestMethod]
    [DataRow("slow", true, false)]
    [DataRow("lost-set", true, false)]
    [DataRow("lost-both", false, true)]
    [DataRow("mismatch", false, false)]
    public async Task TrySetPowerMode_ConfirmsOnceWithoutRewritingAfterDispatch(
        string reply, bool expectedSuccess, bool expectedReadback)
    {
        string name = $"Performix-test-{Guid.NewGuid():N}";
        var source = new AcerPipeSensorSource(name, connectTimeoutMs: 50);
        // Leave a recent failed sensor poll in the cache before PSSvc comes back.
        Assert.IsNull(source.ReadCpuFanRpm());
        Assert.IsNotNull(source.LastError);

        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        CancellationToken token = watchdog.Token;
        using var setter = CreateServer(name);
        var switchTask = Task.Run(() =>
        {
            bool success = source.TrySetPowerMode(4, out string status, out bool fallback, out bool readback);
            return (success, status, fallback, readback);
        });

        await ExpectRequestAsync(setter, [32, 0, 1, 8, 0, 0, 0, 11, 4, 0, 0, 0, 0, 0, 0], token);
        // Open the next listener before completing each exchange to avoid a reconnect race.
        using var getter = CreateServer(name);
        if (reply is "lost-set" or "lost-both")
            setter.Disconnect();
        else
        {
            if (reply == "slow")
                await Task.Delay(950, token); // Longer than the sensor read timeout.
            await setter.WriteAsync(new byte[] { 1, 4, 0, 0, 0, 255, 255, 255, 255 }, token);
        }

        await ExpectRequestAsync(getter, [33, 0, 1, 4, 0, 0, 0, 11, 0, 0, 0], token);
        using var extra = CreateServer(name);
        Task extraConnection = extra.WaitForConnectionAsync(token);
        if (reply == "lost-both")
            getter.Disconnect();
        else
        {
            if (reply == "slow")
                await Task.Delay(950, token);
            byte mode = reply == "mismatch" ? (byte)1 : (byte)4;
            await getter.WriteAsync(new byte[] { 1, 8, 0, 0, 0, 0, mode, 0, 0, 0, 0, 0, 0 }, token);
        }

        var result = await switchTask.WaitAsync(token);
        await watchdog.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => extraConnection, "Unexpected third pipe command.");
        Assert.IsFalse(result.fallback, result.status);
        Assert.AreEqual(expectedSuccess, result.success, result.status);
        Assert.AreEqual(expectedReadback, result.readback, result.status);
    }

    private static NamedPipeServerStream CreateServer(string name) =>
        new(name, PipeDirection.InOut, 3, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private static async Task ExpectRequestAsync(NamedPipeServerStream server, byte[] expected, CancellationToken token)
    {
        await server.WaitForConnectionAsync(token);
        byte[] request = new byte[expected.Length];
        await server.ReadExactlyAsync(request, token);
        CollectionAssert.AreEqual(expected, request);
    }

    // A private test server replaces PSSvc. A separate watchdog bounds the test even if
    // a future change accidentally makes the client's 800 ms cancellation ineffective.
    [TestMethod]
    [DataRow("complete")]
    [DataRow("truncated")]
    [DataRow("stalled")]
    public async Task ReadCpuFanRpm_HandlesIncompleteRepliesWithoutEscapingExceptions(string reply)
    {
        string name = $"Performix-test-{Guid.NewGuid():N}";
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var source = new AcerPipeSensorSource(name, connectTimeoutMs: 2000);
        Task<int?> read = Task.Run(source.ReadCpuFanRpm);
        await server.WaitForConnectionAsync(watchdog.Token);
        byte[] request = new byte[11];
        await server.ReadExactlyAsync(request, watchdog.Token);
        CollectionAssert.AreEqual(
            AcerPipeSensorSource.BuildSensorRequest(AcerPipeSensorSource.SensorCpuFanRpm), request);

        // Header and two bytes of the eight-byte payload for 3614 RPM.
        await server.WriteAsync(new byte[] { 1, 8, 0, 0, 0, 0, 0x1E }, watchdog.Token);
        if (reply == "complete")
            await server.WriteAsync(new byte[] { 0x0E, 0, 0, 0, 0, 0 }, watchdog.Token);
        else if (reply == "truncated")
            server.Disconnect();

        int? rpm = await read.WaitAsync(watchdog.Token);
        if (reply == "complete")
        {
            Assert.AreEqual<int?>(3614, rpm);
            Assert.IsTrue(source.IsPipeAvailable);
            Assert.IsNull(source.LastError);
            return;
        }

        Assert.IsNull(rpm);
        Assert.IsFalse(source.IsPipeAvailable);
        string? error = source.LastError;
        Assert.IsNotNull(error);
        if (reply == "stalled")
            Assert.IsTrue(error.StartsWith("TimeoutException:", StringComparison.Ordinal), error);
        else
            Assert.IsTrue(error.StartsWith("EndOfStreamException:", StringComparison.Ordinal)
                || error.StartsWith("IOException:", StringComparison.Ordinal), error);

        // Another sensor on the same tick must reuse the transport failure.
        Assert.IsFalse(source.TryReadSensor(AcerPipeSensorSource.SensorGpuFanRpm, out _, out _, out string? cached));
        Assert.AreEqual(error, cached);
    }
}
