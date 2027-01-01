using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using static PreySense.Core.Diagnostics.CpuMsrReader;

namespace PreySense.Core.Diagnostics;

// The SafeHandle owns the DLL reference and any device opened through it, in that order.
internal sealed unsafe partial class PawnIntelSession() : SafeHandle(0, true)
{
    private readonly CpuMsrDecoder _decoder = new();
    private readonly bool _hasCoreLimits = X86Base.IsSupported && X86Base.CpuId(0, 0).Eax >= 6 &&
        SupportsCoreLimits(X86Base.CpuId(1, 0).Edx, X86Base.CpuId(6, 0).Eax);
    private nint _device;
    private delegate* unmanaged<nint, int> _close;
    private delegate* unmanaged<nint, byte*, ulong*, nuint, ulong*, nuint, nuint*, int> _execute;
    public override bool IsInvalid => handle == 0;

    internal string? Open()
    {
        if (!IsInvalid || IsClosed) throw new InvalidOperationException("Invalid PawnIO session.");
        if (!CpuMsrReader.IsSupportedMachine()) return "unsupported";
        var module = CpuMsrReader.ReadModule();
        if (!CpuMsrReader.IsTrustedModule(module)) return "untrusted";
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

    internal CpuMsrReading Sample(CpuActivityCounters? counters)
    {
        var turbo = ReadRegister(0x1AD);
        var vr = ReadRegister(0x601);
        var limits = ReadRegister(0x610);
        var units = ReadRegister(0x606);
        var ia = ReadRegister(0x64F);
        var ring = ReadRegister(0x6B1);
        ulong? coreTherm = null;
        int? before = null, after = null;
        if (_hasCoreLimits)
        {
            // The validated 8C/16T SKU fits one processor group. Avoid cached thread
            // IDs and affinity changes. A migration makes the attribution uncertain.
            before = GetCurrentProcessorNumber();
            coreTherm = ReadRegister(0x19C);
            after = GetCurrentProcessorNumber();
        }
        var energy = ReadRegister(0x611);
        var result = _decoder.Decode(turbo, vr, limits, units, ia, ring, energy, Stopwatch.GetTimestamp(),
            coreTherm, before, after, _hasCoreLimits);
        return counters == null || result.Status == "unavailable"
            ? result : result with { Activity = counters.Sample(ReadRegister) };
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetCurrentProcessorNumber();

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
