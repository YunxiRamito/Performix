using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace PreySense.Core.Diagnostics;

/// <summary>
/// Optional telemetry for the validated i9-11900H. Constructing a reader does no I/O.
/// Call Read from a worker thread and reuse the same reader for energy deltas.
/// No driver installation, elevation, service control, or register writes.
/// </summary>
public sealed class CpuMsrReader : IDisposable
{
    private const string ModuleHash = "30A5A302283DE1E080DFEE99E686ECA91D7E53E911095CB91A320FB961F1CE12";
    private readonly Lock _gate = new();
    private PawnIntelSession? _session;
    private bool _disposed;
    private long _failedAt;
    private string? _failure;

    public CpuMsrReading Read() => Read(null);

    internal CpuMsrReading Read(CpuActivityCounters? counters)
    {
        lock (_gate)
        {
            if (_disposed) return new();
            if (_failure is not null && (_failure == "unsupported" ||
                Stopwatch.GetElapsedTime(_failedAt) < TimeSpan.FromSeconds(30)))
                return new() { Status = _failure };

            try
            {
                if (_session is null)
                {
                    _session = new PawnIntelSession();
                    if (_session.Open() is string error) return Failed(error);
                    _failure = null;
                }
                var result = _session.Sample(counters);
                return result.Status == "unavailable" ? Failed(result.Status) : result;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException
                or System.Security.SecurityException or CryptographicException or BadImageFormatException
                or DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException)
            {
                return Failed(e switch
                {
                    FileNotFoundException or DirectoryNotFoundException => "no_driver",
                    UnauthorizedAccessException or System.Security.SecurityException => "access_denied",
                    CryptographicException or BadImageFormatException => "untrusted",
                    _ => "unavailable"
                });
            }
        }
    }

    private CpuMsrReading Failed(string status)
    {
        _session?.Dispose();
        _session = null;
        _failure = status;
        _failedAt = Stopwatch.GetTimestamp();
        return new() { Status = status };
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _session?.Dispose();
            _session = null;
        }
    }

    internal static bool IsSupportedMachine()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return false;
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        return IsSupportedCpu(key?.GetValue("VendorIdentifier") as string,
            key?.GetValue("Identifier") as string, key?.GetValue("ProcessorNameString") as string);
    }

    internal static bool IsSupportedCpu(string? vendor, string? identifier, string? name) =>
        vendor == "GenuineIntel" &&
        identifier?.StartsWith("Intel64 Family 6 Model 141 Stepping ", StringComparison.Ordinal) == true &&
        name?.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("i9-11900H") == true;

    // SDM Vol. 4, Table 2-2. Require thermal monitor, DTS and HWP
    // before sampling IA32_THERM_STATUS[31,14,12].
    internal static bool SupportsCoreLimits(int leaf1Edx, int leaf6Eax) =>
        (leaf1Edx & (1 << 22)) != 0 && (leaf6Eax & 0x81) == 0x81;

    internal static byte[] ReadModule()
    {
        using var resource = typeof(CpuMsrReader).Assembly.GetManifestResourceStream(
            "PreySense.Core.Diagnostics.PawnIO.IntelMSR.bin");
        if (resource is null || resource.Length != 5452) return [];
        var module = new byte[5452];
        resource.ReadExactly(module);
        return module;
    }

    internal static bool IsTrustedModule(byte[] module) =>
        Convert.ToHexString(SHA256.HashData(module)) == ModuleHash;

    internal static string ErrorStatus(int hr) => (uint)hr switch
    {
        0x80070002 or 0x80070003 or 0x80070424 => "no_driver",
        0x80070005 or 0x80070522 => "access_denied",
        _ => "unavailable"
    };
}
