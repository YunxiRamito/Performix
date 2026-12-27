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
    private Session? _session;
    private bool _disposed;
    private long _failedAt;
    private string? _failure;

    public CpuMsrReading Read()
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
                    if (!IsSupportedMachine()) return Failed("unsupported");
                    var module = ReadModule();
                    if (!IsTrustedModule(module)) return Failed("untrusted");
                    _session = new Session();
                    if (_session.Open(module) is string error) return Failed(error);
                    _failure = null;
                }
                var result = _session.Sample();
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

    private static bool IsSupportedMachine()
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

    // The SafeHandle owns the DLL reference and any device opened through it, in that order.
    private sealed unsafe class Session() : SafeHandle(0, true)
    {
        private readonly CpuMsrDecoder _decoder = new();
        private nint _device;
        private delegate* unmanaged<nint, int> _close;
        private delegate* unmanaged<nint, byte*, ulong*, nuint, ulong*, nuint, nuint*, int> _execute;
        public override bool IsInvalid => handle == 0;

        internal string? Open(byte[] module)
        {
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!Path.IsPathFullyQualified(programFiles)) return "no_driver";
            var folder = Path.Combine(programFiles, "PawnIO");
            var path = Path.Combine(folder, "PawnIOLib.dll");
            if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint) ||
                File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                return "untrusted";

            // Deny replacement between signature verification and the absolute-path load.
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!CpuMsrTrust.IsPublisherTrusted(path, file.DangerousGetHandle())) return "untrusted";
            SetHandle(LoadLibraryExW(path, 0, 0x800)); // LOAD_LIBRARY_SEARCH_SYSTEM32
            if (IsInvalid) return "unavailable";

            var open = (delegate* unmanaged<nint*, int>)NativeLibrary.GetExport(handle, "pawnio_open");
            var load = (delegate* unmanaged<nint, byte*, nuint, int>)NativeLibrary.GetExport(handle, "pawnio_load");
            _close = (delegate* unmanaged<nint, int>)NativeLibrary.GetExport(handle, "pawnio_close");
            _execute = (delegate* unmanaged<nint, byte*, ulong*, nuint, ulong*, nuint, nuint*, int>)
                NativeLibrary.GetExport(handle, "pawnio_execute");

            nint device = 0;
            int hr = open(&device);
            if (hr < 0) return ErrorStatus(hr);
            if (device is 0 or -1) return "unavailable";
            _device = device;
            fixed (byte* blob = module)
                hr = load(device, blob, (nuint)module.Length);
            return hr < 0 ? ErrorStatus(hr) : null;
        }

        internal CpuMsrReading Sample()
        {
            var turbo = ReadRegister(0x1AD);
            var vr = ReadRegister(0x601);
            var limits = ReadRegister(0x610);
            var units = ReadRegister(0x606);
            var ia = ReadRegister(0x64F);
            var ring = ReadRegister(0x6B1);
            var energy = ReadRegister(0x611);
            return _decoder.Decode(turbo, vr, limits, units, ia, ring, energy, Stopwatch.GetTimestamp());
        }

        private ulong? ReadRegister(ulong id)
        {
            ulong value = 0;
            nuint written = 0;
            fixed (byte* command = "ioctl_read_msr\0"u8)
            {
                int hr = _execute(_device, command, &id, 1, &value, 1, &written);
                if (hr < 0 && ErrorStatus(hr) == "access_denied") throw new UnauthorizedAccessException();
                return hr >= 0 && written == 1 ? value : null;
            }
        }

        protected override bool ReleaseHandle()
        {
            if (_device != 0) _close(_device);
            NativeLibrary.Free(handle);
            return true;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern nint LoadLibraryExW(string path, nint file, uint flags);
    }
}
