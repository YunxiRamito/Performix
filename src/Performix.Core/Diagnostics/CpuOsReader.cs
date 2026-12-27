using System.Globalization;
using System.Runtime.InteropServices;

namespace PreySense.Core.Diagnostics;

public sealed record CpuOsReading
{
    public string Model { get; init; } = string.Empty;
    public double? BusyPercent { get; init; }
    public double? UtilityPercent { get; init; }
    public double? FrequencyMhz { get; init; }
    public double? EffectiveMhz { get; init; }
    public double? C0Percent { get; init; }
    public double?[] LogicalMhz { get; init; } = [];
    public double?[] LogicalBusyPercent { get; init; } = [];
    public int? MemoryModules { get; init; }
    public int? MemoryTotalGiB { get; init; }
}

/// <summary>
/// Owns one PDH query. A first read (also after a long pause) establishes a
/// baseline without blocking for a second sample. Only active MHz is measured.
/// Windows scheduled time cannot establish hardware C0 residency or effective MHz.
/// </summary>
public sealed class CpuOsReader : IDisposable
{
    private const uint DoubleUncapped = 0x200 | 0x8000;
    private const uint MoreData = 0x800007D2;
    private readonly object _gate = new();
    private readonly CpuOsReading _inventory = CpuOsHardware.ReadInventory();
    private readonly double? _nominalMhz = CpuOsHardware.ReadNominalMhz();
    private readonly CpuOsInstances _instances = new();
    private byte[] _buffer = new byte[4096];
    private nint _query, _busy, _performance, _utility;
    private long? _lastSample;
    private long _retryAfter;
    private bool _disposed;

    public CpuOsReading Read()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            long now = Environment.TickCount64;
            if (now < _retryAfter)
                return _inventory;

            if ((_query == 0 && !OpenQuery()) || PdhCollectQueryData(_query) != 0)
            {
                CloseQuery();
                _retryAfter = now + 30_000;
                return _inventory;
            }

            long? previous = _lastSample;
            _lastSample = now;
            if (!previous.HasValue || now - previous.Value > 30_000)
                return _inventory;

            _instances.Reset();
            ReadInstances(_busy, performance: false);
            ReadInstances(_performance, performance: true);
            double? utility = _utility != 0 &&
                PdhGetFormattedCounterValue(_utility, DoubleUncapped, out _, out var value) == 0
                    ? value.ValidValue : null;
            return _instances.Snapshot(_inventory, _nominalMhz, utility);
        }
    }

    private bool OpenQuery()
    {
        if (PdhOpenQueryW(null, 0, out _query) != 0)
            return false;

        _busy = AddCounter(@"\Processor Information(*)\% Processor Time");
        _performance = AddCounter(@"\Processor Information(*)\% Processor Performance");
        _utility = AddCounter(@"\Processor Information(_Total)\% Processor Utility");
        return _busy != 0 || _performance != 0 || _utility != 0;
    }

    private nint AddCounter(string path) =>
        PdhAddEnglishCounterW(_query, path, 0, out var counter) == 0 ? counter : 0;

    private unsafe void ReadInstances(nint counter, bool performance)
    {
        if (counter == 0)
            return;

        // PDH stores pointers to the instance names inside the same buffer.
        // Consume them while pinned and reuse the storage on subsequent reads.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            uint bytes = (uint)_buffer.Length;
            fixed (byte* buffer = _buffer)
            {
                uint result = PdhGetFormattedCounterArrayW(counter, DoubleUncapped, ref bytes,
                    out uint count, (nint)buffer);
                if (result == 0)
                {
                    var items = (CounterItem*)buffer;
                    for (int i = 0; i < count; i++)
                    {
                        var name = MemoryMarshal.CreateReadOnlySpanFromNullTerminated((char*)items[i].Name);
                        _instances.Add(name, performance, items[i].Value.ValidValue);
                    }
                    return;
                }
                if (result != MoreData)
                    return;
            }

            // On an undersized non-null buffer PDH need not return a valid size.
            bytes = 0;
            if (PdhGetFormattedCounterArrayW(counter, DoubleUncapped, ref bytes, out _, 0) != MoreData
                || bytes is 0 or > 4_194_304)
                return;
            _buffer = new byte[bytes];
        }
    }

    private void CloseQuery()
    {
        if (_query != 0)
            PdhCloseQuery(_query);
        _query = _busy = _performance = _utility = 0;
        _lastSample = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            CloseQuery();
            _disposed = true;
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct CounterValue
    {
        [FieldOffset(0)] public uint Status;
        [FieldOffset(8)] public double Value;
        public readonly double? ValidValue =>
            Status is 0 or 1 && double.IsFinite(Value) && Value >= 0 ? Value : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem
    {
        public nint Name;
        public CounterValue Value;
    }

    [DllImport("pdh.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? source, nint userData, out nint query);

    [DllImport("pdh.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(nint query, string path, nint userData, out nint counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(nint query);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhGetFormattedCounterArrayW(nint counter, uint format,
        ref uint bytes, out uint count, nint buffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(nint counter, uint format,
        out uint type, out CounterValue value);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(nint query);
}

// Join the two wildcard results by numeric instance ID. PDH can return them
// in different orders and include both node subtotals and a global total.
internal sealed class CpuOsInstances
{
    private sealed class Sample
    {
        public double? Busy;
        public double? Performance;
    }

    private readonly SortedDictionary<(int Node, int Index), Sample> _logical = new();
    private readonly Sample _total = new();

    public void Reset()
    {
        _total.Busy = _total.Performance = null;
        foreach (var item in _logical.Values)
            item.Busy = item.Performance = null;
    }

    public void Add(ReadOnlySpan<char> name, bool performance, double? value)
    {
        Sample sample = _total;
        if (!name.Equals("_Total", StringComparison.OrdinalIgnoreCase))
        {
            int comma = name.IndexOf(',');
            if (comma <= 0 ||
                !int.TryParse(name[..comma], NumberStyles.None, CultureInfo.InvariantCulture, out int node) ||
                !int.TryParse(name[(comma + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int id))
                return;

            var key = (node, id);
            if (!_logical.TryGetValue(key, out var existing))
                _logical.Add(key, existing = new Sample());
            sample = existing;
        }

        if (performance)
            sample.Performance = value;
        else
            sample.Busy = value.HasValue ? Math.Clamp(value.Value, 0, 100) : null;
    }

    public CpuOsReading Snapshot(CpuOsReading inventory, double? nominalMhz, double? utility)
    {
        double? ToMhz(double? percent)
        {
            double? mhz = nominalMhz * percent / 100;
            return mhz is > 0 and <= 10_000 ? mhz : null;
        }

        var busy = new double?[_logical.Count];
        var frequency = new double?[_logical.Count];
        int index = 0;
        foreach (var item in _logical.Values)
        {
            busy[index] = item.Busy;
            frequency[index++] = ToMhz(item.Performance);
        }
        return inventory with
        {
            BusyPercent = _total.Busy,
            UtilityPercent = utility,
            FrequencyMhz = ToMhz(_total.Performance),
            LogicalBusyPercent = busy,
            LogicalMhz = frequency
        };
    }
}
