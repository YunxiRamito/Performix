// Shared source for Performix.Core and the .NET Framework 4.x bridge (C# 5).
using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Management;

namespace PreySense.Core.Diagnostics
{
    internal static class CpuTunerGuard
    {
        internal const string Unknown = "unknown";
        internal const string Clear = "clear";
        private static readonly string[] Names = { "ThrottleStop", "PerfTune", "XtuUi", "XtuUiLauncher", "XtuCLI" };

        internal static bool IsIntelClient(string name)
        {
            return Names.Skip(1).Contains(name, StringComparer.OrdinalIgnoreCase);
        }

        internal static string Check()
        {
            return Check(name =>
            {
                var processes = Process.GetProcessesByName(name);
                foreach (var process in processes) process.Dispose();
                return processes.Length > 0;
            }, CheckInventory);
        }

        // An incomplete inventory is never permission to submit a change.
        internal static string Check(Func<string, bool> running, Func<string> inventory)
        {
            bool complete = true;
            foreach (string name in Names)
            {
                try { if (running(name)) return name; }
                catch (Exception) { complete = false; }
            }
            try
            {
                var result = inventory();
                if (Names.Contains(result, StringComparer.OrdinalIgnoreCase)) return result;
                return complete && result == Clear ? Clear : Unknown;
            }
            catch (Exception) { return Unknown; }
        }

        // A restricted view can contain the current process while omitting all
        // host apps. This supported SDK needs XtuService, so require positive
        // evidence of both the caller and the service in the same inventory.
        internal static string NegativeInventory(bool foundSelf, bool foundService)
        {
            return foundSelf && foundService ? Clear : Unknown;
        }

        private static string CheckInventory()
        {
            int current;
            using (var self = Process.GetCurrentProcess()) current = self.Id;
            string query = "SELECT Name,ProcessId FROM Win32_Process WHERE ProcessId=" +
                current.ToString(CultureInfo.InvariantCulture) + " OR Name='XtuService.exe' OR " +
                String.Join(" OR ", Names.Select(name => "Name='" + name + ".exe'"));
            using (var search = new ManagementObjectSearcher(query))
            {
                search.Options.Timeout = TimeSpan.FromSeconds(2);
                bool foundSelf = false, foundService = false;
                using (var results = search.Get())
                {
                    foreach (ManagementBaseObject item in results)
                    using (item)
                    {
                        if (Convert.ToInt32(item["ProcessId"], CultureInfo.InvariantCulture) == current)
                        {
                            foundSelf = true;
                            continue;
                        }
                        if (String.Equals(item["Name"] as string, "XtuService.exe", StringComparison.OrdinalIgnoreCase))
                        {
                            foundService = true;
                            continue;
                        }
                        foreach (string name in Names)
                            if (String.Equals(item["Name"] as string, name + ".exe", StringComparison.OrdinalIgnoreCase))
                                return name;
                        return Unknown;
                    }
                }
                return NegativeInventory(foundSelf, foundService);
            }
        }
    }
}
