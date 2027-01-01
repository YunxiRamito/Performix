// The probing half of the brand detection: read the machine's vendor, then list its OEM
// services. OemBrand.cs holds the pure mapping tables (official brand names, service tokens,
// protected services); this file is the only part that touches Windows.
//
// SOURCE OF THE BRAND — real probes only, never a guess:
//   HKLM\HARDWARE\DESCRIPTION\System\BIOS\SystemManufacturer    (what Win32_ComputerSystem
//                                                               .Manufacturer returns)
//   HKLM\HARDWARE\DESCRIPTION\System\BIOS\BaseBoardManufacturer (the board's own field; covers
//                                                               machines whose system field is
//                                                               the ODM builder instead)
//   WMI Win32_ComputerSystem.Manufacturer / Win32_BaseBoard.Manufacturer as the fallback when
//   the registry value is absent.
// Both reads are read-only and cheap. If neither yields a recognisable vendor the brand stays
// Unknown and the page says so in neutral words — a guessed brand is worse than no brand.
//
// Caching: the vendor cannot change while the process runs, and the shell drops the whole page
// tree every time the window hides to the tray (S6), so an uncached probe would hit the registry
// on every show. The service list is NOT cached: it is the live state of the machine.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.ServiceProcess;
using Microsoft.Win32;
using PreySense.Core.Services;

namespace Predex.WinUI.Services
{
    /// <summary>What the Services page needs to know about the machine it runs on.</summary>
    public sealed record OemIdentity(
        OemBrand Brand,
        string? SystemManufacturer,
        string? BaseBoardManufacturer)
    {
        /// <summary>Vendor name in the vendor's own spelling, or null when not identified.</summary>
        public string? BrandName => OemBrandCatalog.DisplayName(Brand);

        public bool IsIdentified => BrandName is not null;

        /// <summary>
        /// True only for the vendors this build can actually act on. Stopping OEM services is a
        /// vendor-specific operation and Core implements the Acer allowlist. Every other brand
        /// lists its services read-only and the page says
        /// the action is not implemented instead of pretending.
        /// </summary>
        public bool CanManageServices => Brand == OemBrand.Acer;
    }

    /// <summary>
    /// The one place the brand-named page title is composed, so the shell title bar, the Settings
    /// entry and the Services page itself cannot drift: "{0} services" through
    /// LocalizationService, or the neutral "Vendor services" when the vendor is unknown.
    /// </summary>
    public static class ServicesTitle
    {
        public static string For(OemIdentity identity)
        {
            string? brand = identity.BrandName;
            return brand is null
                ? PreySense.Frontend.Services.LocalizationService.Translate("Vendor services")
                : PreySense.Frontend.Services.LocalizationService.Format("{0} services", brand);
        }
    }

    internal static class OemBrandProbe
    {
        private const string BiosKey = @"HARDWARE\DESCRIPTION\System\BIOS";

        private static OemIdentity? _cached;

        /// <summary>Detected vendor for this process. Never throws.</summary>
        public static OemIdentity Detect()
        {
            if (_cached is not null) return _cached;

            string? system = ReadRegistry("SystemManufacturer") ?? ReadWmi("Win32_ComputerSystem", "Manufacturer");
            string? board = ReadRegistry("BaseBoardManufacturer") ?? ReadWmi("Win32_BaseBoard", "Manufacturer");

            OemBrand brand = OemBrandCatalog.Detect(system, board);
            _cached = new OemIdentity(brand, system, board);
            ShellLog.Write("services",
                $"brand={brand} ({OemBrandCatalog.DisplayName(brand) ?? "unidentified"}) " +
                $"system='{system ?? "?"}' board='{board ?? "?"}'");
            return _cached;
        }

        /// <summary>
        /// The brand's OEM services that exist on this machine. Acer goes through Core's own
        /// discovery (AcerServiceDebloater.GetAllAcerServiceNames) so the list this page shows
        /// includes discoverable read-only services. Other brands use the token table
        /// in OemBrandCatalog. Unknown brand → empty list.
        /// </summary>
        public static OemServiceScan ListServices(OemBrand brand)
        {
            if (brand == OemBrand.Unknown) return new([], false);

            bool complete;
            List<OemServiceRef> candidates;
            if (brand == OemBrand.Acer)
            {
                // Core also accepts matches on DisplayName. A second token filter on just
                // the service name would silently omit some of the services the switch affects.
                candidates = AcerServiceDebloater.GetAllAcerServiceNames(out complete)
                    .Where(name => !OemBrandCatalog.ProtectedServices.Contains(name))
                    .Select(name => new OemServiceRef(name, name))
                    .ToList();
            }
            else
            {
                candidates = OemBrandCatalog.Filter(brand, EnumerateInstalledServices(out complete));
            }

            var entries = candidates.Select(candidate => ReadService(brand, candidate))
                .OrderBy(entry => entry.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return new(entries, complete);
        }

        private static OemServiceEntry ReadService(OemBrand brand, OemServiceRef candidate)
        {
            string displayName = candidate.DisplayName;
            bool managed = brand == OemBrand.Acer && AcerServiceDebloater.IsManagedService(candidate.Name);
            try
            {
                using var controller = new ServiceController { ServiceName = candidate.Name };
                if (!string.IsNullOrWhiteSpace(controller.DisplayName))
                    displayName = controller.DisplayName;

                bool disabled = controller.StartType == ServiceStartMode.Disabled;
                var state = controller.Status switch
                {
                    ServiceControllerStatus.Running => OemServiceState.Running,
                    ServiceControllerStatus.Stopped => disabled ? OemServiceState.Disabled : OemServiceState.NotRunning,
                    _ => OemServiceState.Unknown
                };
                return new(candidate.Name, displayName, state, managed, disabled);
            }
            catch (Exception ex)
            {
                return new(candidate.Name, displayName, OemServiceEntry.ReadFailure(ex), managed);
            }
        }

        private static List<OemServiceRef> EnumerateInstalledServices(out bool complete)
        {
            var services = new List<OemServiceRef>();
            complete = true;
            try
            {
                foreach (ServiceController controller in ServiceController.GetServices())
                {
                    using (controller)
                    {
                        try
                        {
                            services.Add(new OemServiceRef(controller.ServiceName, controller.DisplayName));
                        }
                        catch
                        {
                            // A service can vanish between enumeration and read.
                            complete = false;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                complete = false;
                ShellLog.Write("services", $"service enumeration failed: {ex.GetType().Name}: {ex.Message}");
            }
            return services;
        }

        private static string? ReadRegistry(string name)
        {
            try
            {
                using RegistryKey? key = Registry.LocalMachine.OpenSubKey(BiosKey);
                string? value = (key?.GetValue(name) as string)?.Trim();
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }
            catch
            {
                return null;
            }
        }

        private static string? ReadWmi(string wmiClass, string property)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher($"SELECT {property} FROM {wmiClass}");
                foreach (ManagementObject instance in searcher.Get())
                {
                    using (instance)
                    {
                        string? value = instance[property] as string;
                        if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
                    }
                }
            }
            catch (Exception ex)
            {
                ShellLog.Write("services", $"WMI {wmiClass}.{property} failed: {ex.GetType().Name}: {ex.Message}");
            }
            return null;
        }
    }
}
