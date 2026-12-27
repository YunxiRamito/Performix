using System.Buffers;
using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;

namespace PreySense.Core.Diagnostics;

/// Optional, display-only HWiNFO SM2 sensor snapshot. Never feeds a hardware or scheduling decision.
/// Layout reference: https://github.com/Seraksab/Hwinfo.SharedMemory.Net/blob/main/Hwinfo.SharedMemory/SharedMemoryElements.cs
public sealed record CpuVoltageTelemetry(double? CoreMv = null, double? CacheMv = null)
{
    internal static CpuVoltageTelemetry Read()
    {
        try
        {
            using var map = MemoryMappedFile.OpenExisting(@"Global\HWiNFO_SENS_SM2", MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            if (view.Capacity is < 44 or > 4_194_304) return new();
            using var gate = Mutex.OpenExisting(@"Global\HWiNFO_SM2_MUTEX");
            bool owned = false;
            byte[] data = ArrayPool<byte>.Shared.Rent((int)view.Capacity);
            try
            {
                try { owned = gate.WaitOne(20); }
                catch (AbandonedMutexException) { owned = true; return new(); }
                if (!owned) return new();
                int size = view.ReadArray(0, data, 0, (int)view.Capacity);
                gate.ReleaseMutex();
                owned = false;
                return Parse(data.AsSpan(0, size), DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            }
            finally
            {
                if (owned) gate.ReleaseMutex();
                ArrayPool<byte>.Shared.Return(data, clearArray: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or
            WaitHandleCannotBeOpenedException or ArgumentException or System.Security.SecurityException)
        {
            return new();
        }
    }

    private static int I32(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);

    private static ReadOnlySpan<byte> Label(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        return end > 0 ? bytes[..end] : default;
    }

    internal static CpuVoltageTelemetry Parse(ReadOnlySpan<byte> data, long now)
    {
        if (data.Length < 44 || !data.StartsWith("HWiS"u8) || I32(data, 4) != 2) return new();
        long poll = BinaryPrimitives.ReadInt64LittleEndian(data[12..]);
        if (poll < now - 10 || poll > now + 1) return new();
        int sensors = I32(data, 20), stride = I32(data, 24), count = I32(data, 28);
        int readings = I32(data, 32), step = I32(data, 36), rows = I32(data, 40);
        if (sensors < 44 || stride < 264 || count is < 1 or > 4096 ||
            readings < sensors + (long)stride * count || step < 316 || rows is < 1 or > 12000 ||
            readings + (long)step * rows > data.Length) return new();
        double? core = null, cache = null;
        int coreMatches = 0, cacheMatches = 0;
        for (int i = 0; i < rows; i++)
        {
            var row = data.Slice(readings + i * step, step);
            if (I32(row, 0) != 2) continue; // SENSOR_TYPE_VOLT
            int index = I32(row, 4);
            if ((uint)index >= (uint)count) continue;
            var sensor = Label(data.Slice(sensors + index * stride + 8, 128));
            if (!sensor.StartsWith("CPU [#0]"u8)) continue;
            var name = Label(row.Slice(12, 128));
            var unit = Label(row.Slice(268, 16));
            var raw = BinaryPrimitives.ReadDoubleLittleEndian(row[284..]);
            double mv = unit.SequenceEqual("V"u8) ? raw * 1000 : unit.SequenceEqual("mV"u8) ? raw : double.NaN;
            if (!double.IsFinite(mv) || Math.Abs(mv) > 1000) continue;
            if (name.SequenceEqual("IA Voltage Offset"u8)) { core = mv; coreMatches++; }
            if (name.SequenceEqual("CLR (CBo/LLC/Ring) Voltage Offset"u8)) { cache = mv; cacheMatches++; }
        }
        return new(coreMatches == 1 ? core : null, cacheMatches == 1 ? cache : null);
    }
}
