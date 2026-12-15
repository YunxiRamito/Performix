using System.IO.Pipes;
using PreySense.Core.Hardware;

namespace PreySense.Tests;

[TestClass]
public sealed class AcerPipeTransportTests
{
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
