using System.Globalization;
using System.Text.Json;

namespace PreySense.Core.Hardware;

/// <summary>Only acknowledge a validated proposal after power/mode and recovery checks.</summary>
internal static class CpuBridgeProtocol
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    internal static string Canonical(string value, bool allowMissing = false)
    {
        if (value.Length > 2048) throw new InvalidDataException("XTU snapshot too long.");
        var parts = value.Split(',');
        if (parts.Length != 14 || parts[0] != "v1") throw new InvalidDataException("Invalid XTU snapshot.");
        for (int i = 1; i < parts.Length; i++)
        {
            if (allowMissing && parts[i] == "--") continue;
            if (!decimal.TryParse(parts[i], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    Invariant, out decimal number))
                throw new InvalidDataException("Invalid XTU reading.");
            parts[i] = number.ToString("0.############################", Invariant);
        }
        return string.Join(",", parts);
    }

    internal static async Task<string> ExchangeAsync(TextReader output, TextWriter input,
        Func<string, string, Task>? prepare, CancellationToken token)
    {
        var line = await output.ReadLineAsync(token);
        if (line?.StartsWith("READY ", StringComparison.Ordinal) == true)
        {
            var parts = line[6..].Split('|');
            if (prepare == null || parts.Length != 2) throw new InvalidDataException("Unexpected XTU proposal.");
            await prepare(Canonical(parts[0]), Canonical(parts[1]));
            token.ThrowIfCancellationRequested();
            await input.WriteLineAsync("COMMIT".AsMemory(), token);
            await input.FlushAsync(token);
            line = await output.ReadLineAsync(token);
        }
        else if (prepare != null && line?.StartsWith("OK ", StringComparison.Ordinal) == true)
            throw new InvalidDataException("Missing XTU proposal.");
        if (line == null || line.Length > 2048 || !line.StartsWith("OK ", StringComparison.Ordinal))
            throw new InvalidOperationException(line?.StartsWith("ERROR ", StringComparison.Ordinal) == true
                ? line[6..] : "Invalid Intel XTU response.");
        var result = line[3..].Split('|');
        if (result.Length != (prepare == null ? 2 : 1))
            throw new InvalidDataException("Incomplete Intel XTU response.");
        result[0] = Canonical(result[0], allowMissing: prepare == null);
        return string.Join("|", result);
    }
}

/// <summary>Evidence for manual recovery after a crash. Never deserialize it into a write request.</summary>
internal sealed class CpuRecoveryJournal(string directory)
{
    private readonly string _path = Path.Combine(directory, $"cpu-recovery-{Guid.NewGuid():N}.json");
    public bool HasPrevious => Directory.Exists(directory) &&
        Directory.EnumerateFiles(directory, "cpu-recovery-*.json").Any(p => p != _path);

    public void Save(CpuRecovery? record)
    {
        if (record == null)
        {
            File.Delete(_path);
            return;
        }
        Directory.CreateDirectory(directory);
        string temp = _path + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, new
                {
                    timestamp = DateTimeOffset.Now,
                    fields = "v1,PL1_W,PL2_W,Core_mV,Cache_mV,GPU_mV,1C,2C,3C,4C,5C,6C,7C,8C",
                    record.Original, record.Last, record.Pending
                });
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, _path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
