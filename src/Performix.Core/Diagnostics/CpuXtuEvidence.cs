using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace PreySense.Core.Diagnostics;

/// Boot messages are historical evidence only. Never treat them as live voltage settings.
public sealed record CpuXtuEvidence(bool? RestrictedThisBoot = null, DateTime? LogTime = null,
    double? CoreMv = null, double? CacheMv = null)
{
    internal static CpuXtuEvidence Inspect()
    {
        var result = new CpuXtuEvidence();
        try
        {
            var root = new DirectoryInfo(Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.CommonApplicationData), @"Intel\Intel Extreme Tuning Utility\Logs"));
            if (!root.Exists || new DriveInfo(root.Root.Name).DriveType != DriveType.Fixed) return result;
            for (var dir = root; dir != null; dir = dir.Parent)
                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) return result;
            var timer = Stopwatch.StartNew();
            var boot = DateTime.Now.AddMilliseconds(-Environment.TickCount64);
            var buffer = new byte[65536];
            var files = root.EnumerateFiles("XtuCore.*.log").Take(4096)
                .OrderByDescending(f => f.Name, StringComparer.Ordinal).Take(192);
            foreach (var file in files)
            {
                if (timer.ElapsedMilliseconds > 1500) break;
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                try
                {
                    using var input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete);
                    int n = input.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                    using var reader = new StreamReader(new MemoryStream(buffer, 0, n), Encoding.UTF8);
                    var record = Parse(reader, boot, DateTime.Now);
                    if (record.RestrictedThisBoot == true) result = result with { RestrictedThisBoot = true };
                    if (record.LogTime != null)
                        return record with { RestrictedThisBoot = result.RestrictedThisBoot };
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return result;
    }

    internal static CpuXtuEvidence Parse(TextReader reader, DateTime boot, DateTime now)
    {
        bool? limited = null;
        DateTime? when = null;
        double? core = null, ring = null;
        bool ambiguous = false;
        while (reader.ReadLine() is { } line)
        {
            // XTU trims trailing fractional zeros, sometimes down to whole seconds.
            // Parse the entire field so a longer or malformed stamp cannot be truncated.
            int separator = line.IndexOf('|');
            if (separator is not (19 or >= 21 and <= 27) || !DateTime.TryParseExact(line.AsSpan(0, separator),
                "yyyy/MM/dd-HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture, DateTimeStyles.None, out var stamp)
                || stamp > now) continue;
            if (stamp >= boot && line.Contains("Platform compatibility check failure", StringComparison.Ordinal) &&
                line.Contains("Virtualization-based security", StringComparison.Ordinal)) limited = true;
            bool isCore = line.Contains("|CpuVoltageOffset] has a boot value record", StringComparison.Ordinal);
            if (!isCore && !line.Contains("|Ring Voltage Offset] has a boot value record", StringComparison.Ordinal)) continue;
            const string marker = ", but booted with ";
            int start = line.IndexOf(marker, StringComparison.Ordinal);
            if (start < 0) continue;
            var tail = line.AsSpan(start + marker.Length);
            int end = tail.IndexOf(';');
            if (end < 1 || !double.TryParse(tail[..end], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out double mv) || !double.IsFinite(mv) || Math.Abs(mv) > 1000) continue;
            if ((isCore ? core : ring) != null || (when.HasValue && (when.Value - stamp).Duration().TotalSeconds > 5))
                ambiguous = true;
            when ??= stamp;
            if (isCore) core = mv; else ring = mv;
        }
        return ambiguous ? new(limited) : new(limited, when, core, ring);
    }
}
