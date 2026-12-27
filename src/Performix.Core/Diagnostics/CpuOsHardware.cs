using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using PreySense.Core.Hardware;

namespace PreySense.Core.Diagnostics;

internal static class CpuOsHardware
{
    private static readonly Lazy<CpuOsReading> Inventory = new(() => new CpuOsReading
    {
        Model = ReadModel(),
        MemoryModules = ReadModules(),
        MemoryTotalGiB = GetPhysicallyInstalledSystemMemory(out ulong kib) && kib > 0
            ? (int)Math.Round(kib / 1048576d) : null
    });

    public static CpuOsReading ReadInventory() => Inventory.Value;

    private static string ReadModel()
    {
        try
        {
            return (Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0",
                "ProcessorNameString", null) as string)?.Trim() ?? string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return string.Empty;
        }
    }

    public static double? ReadNominalMhz()
    {
        if (CpuTelemetryReader.DiscoverReferenceClockMhz(null) is double reference)
            return reference;

        // MaxMhz is only a reference for the PDH performance ratio. CurrentMhz
        // may be fixed at the rated frequency even when the CPU is boosting.
        const int processorInformation = 11;
        uint count = GetActiveProcessorCount(ushort.MaxValue);
        if (count is 0 or > 4096)
            return null;
        var info = new ProcessorPower[count];
        if (CallNtPowerInformation(processorInformation, 0, 0, info,
                count * (uint)Marshal.SizeOf<ProcessorPower>()) != 0)
            return null;
        uint nominal = info[0].MaxMhz;
        return nominal is > 100 and < 10_000 && info.All(p => p.MaxMhz == nominal) ? nominal : null;
    }

    private static int? ReadModules()
    {
        const uint rawSmbios = 0x52534D42; // 'RSMB'
        uint size = GetSystemFirmwareTable(rawSmbios, 0, null, 0);
        if (size is < 8 or > 16_777_216)
            return null;
        var buffer = new byte[size];
        if (GetSystemFirmwareTable(rawSmbios, 0, buffer, size) != size)
            return null;
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(4));
        return length <= size - 8 ? CountModules(buffer.AsSpan(8, (int)length)) : null;
    }

    // SMBIOS type 17 describes a memory device. Count populated entries only.
    // Firmware can describe soldered devices and does not establish channel mode.
    internal static int? CountModules(ReadOnlySpan<byte> table)
    {
        int count = 0;
        while (!table.IsEmpty)
        {
            if (table.Length < 4 || table[1] < 4 || table[1] > table.Length)
                return null;
            if (table[0] == 127)
                break;
            if (table[0] == 17)
            {
                if (table[1] < 14)
                    return null;
                ushort size = BinaryPrimitives.ReadUInt16LittleEndian(table[12..]);
                if (size == 0xFFFF)
                    return null;
                if (size != 0)
                    count++;
            }
            table = table[table[1]..];
            int end = table.IndexOf("\0\0"u8);
            if (end < 0)
                return null;
            table = table[(end + 2)..];
        }
        return count > 0 ? count : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessorPower
    {
        public uint Number, MaxMhz, CurrentMhz, MhzLimit, MaxIdleState, CurrentIdleState;
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetActiveProcessorCount(ushort group);

    [DllImport("powrprof.dll")]
    private static extern int CallNtPowerInformation(int level, nint input, uint inputLength,
        [Out] ProcessorPower[] output, uint outputLength);

    [DllImport("kernel32.dll")]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalKiB);

    [DllImport("kernel32.dll")]
    private static extern uint GetSystemFirmwareTable(uint provider, uint tableId, [Out] byte[]? buffer, uint size);
}
