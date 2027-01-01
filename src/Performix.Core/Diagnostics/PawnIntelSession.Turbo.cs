using Microsoft.Win32;
using PreySense.Core.Hardware;

namespace PreySense.Core.Diagnostics;

internal sealed unsafe partial class PawnIntelSession : ITurboTable
{
    private const ulong TurboRatioLimit = 0x1AD;
    private const ulong PlatformInfo = 0xCE;
    private const ulong PackagePowerLimit = 0x610;

    internal static bool IsValidatedLaptop()
    {
        if (!CpuMsrReader.IsSupportedMachine()) return false;
        using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        return bios?.GetValue("SystemManufacturer") as string == "Acer"
            && bios.GetValue("SystemProductName") as string == "Predator PH317-55"
            && bios.GetValue("BaseBoardProduct") as string == "RAV4_TLS";
    }

    internal ulong ReadPowerLimit() => ReadChecked(PackagePowerLimit);
    public ulong ReadTable() => ReadChecked(TurboRatioLimit);
    // Intel SDM Vol. 4, MSR_PLATFORM_INFO[28]. Do not attempt a probe write on a read-only CPU.
    public bool CanProgram() => (ReadChecked(PlatformInfo) & (1UL << 28)) != 0;

    private ulong ReadChecked(ulong register)
    {
        if (IsInvalid || IsClosed || _device == 0) throw new InvalidOperationException("PawnIO is not open.");
        var result = ReadRegister(register);
        if (result is null or 0 or ulong.MaxValue)
            throw new InvalidOperationException($"MSR 0x{register:X} unavailable.");
        return result.Value;
    }

    void ITurboTable.Replace(ulong expected, ulong desired)
    {
        if (!RatioRecord.Allowed(expected, desired) || !IsValidatedLaptop())
            throw new TurboWriteNotStarted("Unsupported ratio transition or laptop.");
        if (!CanProgram() || ReadTable() != expected)
            throw new TurboWriteNotStarted("Ratio table is read-only or has changed.");
        // PH317-55 has eight active-core-count fields occupying the full register.
        // Only the three complete, prevalidated tables can reach the signed module.
        ulong* input = stackalloc ulong[2] { TurboRatioLimit, desired };
        nuint written = 0;
        fixed (byte* command = "ioctl_write_msr\0"u8)
        {
            int hr = _execute(_device, command, input, 2, null, 0, &written);
            if (hr != 0 || written != 0)
                throw new InvalidOperationException($"PawnIO ratio request failed (0x{hr:X8}, output={written}).");
        }
    }
}
