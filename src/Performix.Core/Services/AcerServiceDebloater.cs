using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.ServiceProcess;
using System.Text.Json;
using System.Text.Json.Serialization;
using PreySense.Core.Configuration;
using PreySense.Helpers;

namespace PreySense.Core.Services
{
    public class ServiceStatusInfo
    {
        public string ServiceName { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public bool IsInstalled { get; set; }
        public bool IsRunning { get; set; }
        public ServiceStartMode StartType { get; set; } = ServiceStartMode.Manual;
    }

    public static class AcerServiceDebloater
    {
        public static readonly string[] ManagedServices = new[]
        {
            "AASSvc",
            "AcerCCAgentSvis",
            "AcerDeviceEnablingServiceV2",
            "AcerDIAgentSvis",
            "AcerLightingService",
            "AcerQAAgentSvis",
            "AcerServiceSvc",
            "AICO2_svc",
            "AICO_svc",
            "ASMSvc",
            "AcerSysHardwareService",
            "AcerHardwareService",
            "PredatorSenseService",
            "AcerCentralService"
        };

        // Discovery is broader than write access. Never infer ownership from executable
        // paths, process metadata, display names, or a saved configuration alone.
        private static readonly HashSet<string> WritableNames = new(ManagedServices, StringComparer.OrdinalIgnoreCase);
        public static bool IsManagedService(string? name) =>
            name != null && WritableNames.Contains(name) && !ExcludedServiceNames.Contains(name);

        private static readonly HashSet<string> ExcludedServiceNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "PreySense",
            // PSSvc is the Predator sensor/named-pipe service. Its DisplayName ("Predator Service")
            // matches the dynamic Acer/Predator discovery rule, but it owns the pipe this app uses for
            // mode switching (cmd 32) and fan/RPM telemetry. Disabling it silently breaks both: the
            // mode write falls back to a direct Acer WMI call that always fails on this platform, and
            // temperatures degrade to the ACPI thermal zone. Never disable it.
            "PSSvc",
            "Psched",
            "IntcAzAudAddService",
            "DtsApo4Service",
            "AcerApplicationBaseDriver_Device"
        };

        /// <summary>
        /// Returns all known and dynamically discovered Acer/Predator services on this machine.
        /// </summary>
        public static List<string> GetAllAcerServiceNames()
            => GetAllAcerServiceNames(out _);

        /// <summary>
        /// The built-in candidates are still returned if service enumeration fails.
        /// Readers must not interpret an incomplete scan as proof that no services exist.
        /// </summary>
        public static List<string> GetAllAcerServiceNames(out bool enumerationSucceeded)
        {
            enumerationSucceeded = false;
            var services = new HashSet<string>(ManagedServices, StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var sc in ServiceController.GetServices())
                {
                    using (sc)
                    {
                        string sName = sc.ServiceName;
                        string dName = sc.DisplayName ?? "";

                        if (ExcludedServiceNames.Contains(sName))
                            continue;

                        bool isMatch = sName.StartsWith("Acer", StringComparison.OrdinalIgnoreCase)
                            || sName.StartsWith("Predator", StringComparison.OrdinalIgnoreCase)
                            || sName.Equals("AASSvc", StringComparison.OrdinalIgnoreCase)
                            || sName.Equals("ASMSvc", StringComparison.OrdinalIgnoreCase)
                            || sName.StartsWith("AICO", StringComparison.OrdinalIgnoreCase)
                            || dName.Contains("Acer", StringComparison.OrdinalIgnoreCase)
                            || dName.Contains("Predator", StringComparison.OrdinalIgnoreCase);

                        if (isMatch)
                        {
                            services.Add(sName);
                        }
                    }
                }
                enumerationSucceeded = true;
            }
            catch (Exception ex)
            {
                AppLogger.Log($"AcerServiceDebloater: Error enumerating system services: {ex.Message}");
            }

            return services.ToList();
        }

        public static List<ServiceStatusInfo> GetServicesStatus()
        {
            var list = new List<ServiceStatusInfo>();
            var allNames = GetAllAcerServiceNames();
            foreach (var name in allNames)
            {
                try
                {
                    using var sc = new ServiceController(name);
                    list.Add(new ServiceStatusInfo
                    {
                        ServiceName = name,
                        DisplayName = sc.DisplayName,
                        IsInstalled = true,
                        IsRunning = sc.Status == ServiceControllerStatus.Running,
                        StartType = sc.StartType
                    });
                }
                catch
                {
                    list.Add(new ServiceStatusInfo
                    {
                        ServiceName = name,
                        DisplayName = name,
                        IsInstalled = false,
                        IsRunning = false
                    });
                }
            }
            return list;
        }

        private const string RestoreKey = "AcerServiceRestoreV1";
        private static readonly object Gate = new();
        public static string? LastError { get; private set; }

        public static bool AreAllServicesDisabled() =>
            TryGetAllServicesDisabled(out var disabled) && disabled;

        public static bool TryGetAllServicesDisabled(out bool disabled)
        {
            disabled = false;
            try
            {
                var states = new WindowsServices().Installed().Select(WindowsServices.ReadState).ToArray();
                if (states.Length == 0) return false;
                disabled = states.All(s => s.Mode == ServiceStartMode.Disabled && !s.Running);
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Log($"Acer service scan failed: {ex.Message}");
                return false;
            }
        }

        public static bool HasPendingRestore()
        {
            try { return ConfigurationService.Instance.GetSnapshot().AdditionalSettings?.ContainsKey(RestoreKey) == true; }
            catch (Exception ex)
            {
                AppLogger.Log($"Acer service restore state unavailable: {ex.Message}");
                return false;
            }
        }

        public static bool StopAndDisableAll() => StopAndDisableAll(null);
        public static bool StopAndDisableAll(IReadOnlyCollection<string>? confirmedNames) =>
            Run(batch => batch.Disable(confirmedNames));

        public static bool EnableAndStartAll() => Run(batch => batch.Restore());

        private static bool Run(Action<ServiceBatch> operation)
        {
            lock (Gate)
            {
                LastError = null;
                try
                {
                    var config = ConfigurationService.Instance;
                    operation(new ServiceBatch(new WindowsServices(), () => ReadRestore(config.GetSnapshot()),
                        pending => config.Update(cfg => SaveRestore(cfg, pending))));
                    return true;
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    AppLogger.Log($"Acer service operation failed: {LastError}");
                    return false;
                }
            }
        }

        // Extension data survives older builds. No service name from the journal is
        // trusted until the whole batch passes validation. The old bool alone cannot
        // reconstruct Manual/Automatic, previous running state, or user-disabled services.
        internal static State[] ReadRestore(PreySenseConfig config)
        {
            if (config.AdditionalSettings?.TryGetValue(RestoreKey, out var element) != true) return [];
            return element.Deserialize<State[]>() is { Length: > 0 } states
                ? states : throw new InvalidDataException("Acer service restore record is invalid.");
        }

        internal static void SaveRestore(PreySenseConfig config, State[] pending)
        {
            if (pending.Length == 0) config.AdditionalSettings?.Remove(RestoreKey);
            else (config.AdditionalSettings ??= new())[RestoreKey] = JsonSerializer.SerializeToElement(pending);
            config.General.AcerServicesDebloated = pending.Length != 0;
        }

        internal sealed record State([property: JsonRequired] string Name,
            [property: JsonRequired] ServiceStartMode Mode, [property: JsonRequired] bool Running);

        internal interface IServiceBackend
        {
            IReadOnlyList<string> Installed();
            State Read(string name);
            void Stop(string name);
            void Start(string name);
            void ChangeMode(string name, ServiceStartMode mode);
        }

        // A journal entry is committed before touching the corresponding service.
        // If a batch fails, only entries that could not be restored remain for retry.
        internal sealed class ServiceBatch(IServiceBackend services, Func<State[]> load, Action<State[]> save)
        {
            public void Disable(IReadOnlyCollection<string>? confirmedNames)
            {
                if (load().Length != 0)
                    throw new InvalidOperationException("Restore the pending Acer service changes first.");

                var names = services.Installed().Where(IsManagedService)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Where(n => confirmedNames == null || confirmedNames.Contains(n, StringComparer.OrdinalIgnoreCase));
                var plan = names.Select(services.Read).Where(s => s.Mode != ServiceStartMode.Disabled).ToArray();
                if (plan.Length == 0) throw new InvalidOperationException("No enabled Acer services found.");
                Validate(plan);

                var pending = new List<State>();
                foreach (var before in plan)
                {
                    try
                    {
                        if (services.Read(before.Name) != before)
                            throw new InvalidOperationException("Service state changed. Refresh and try again.");
                        save([.. pending, before]);
                        pending.Add(before);
                        if (before.Running) services.Stop(before.Name);
                        services.ChangeMode(before.Name, ServiceStartMode.Disabled);
                        if (services.Read(before.Name) != new State(before.Name, ServiceStartMode.Disabled, false))
                            throw new InvalidOperationException("Stop or startup mode could not be verified.");
                    }
                    catch (Exception ex)
                    {
                        var failure = $"Disable {before.Name}: {ex.Message}";
                        if (pending.Count > 0)
                        {
                            try { Restore(); }
                            catch (Exception undo)
                            {
                                throw new InvalidOperationException($"{failure} Restore pending. {undo.Message}", ex);
                            }
                        }
                        throw new InvalidOperationException(failure, ex);
                    }
                }
            }

            public void Restore()
            {
                var records = load();
                if (records.Length == 0)
                    throw new InvalidOperationException("No saved Acer service state to restore.");
                Validate(records);
                var pending = records.ToList();
                var failures = new List<string>();
                foreach (var before in records.Reverse())
                {
                    try
                    {
                        var current = services.Read(before.Name);
                        if (current.Mode == ServiceStartMode.Disabled)
                        {
                            services.ChangeMode(before.Name, before.Mode);
                            current = services.Read(before.Name);
                            if (current.Mode != before.Mode)
                                throw new InvalidOperationException("Restored startup mode could not be verified.");
                        }
                        else if (current.Mode != before.Mode)
                            throw new InvalidOperationException("Startup mode was changed outside Performix.");
                        if (before.Running && !current.Running) services.Start(before.Name);
                        var after = services.Read(before.Name);
                        if (after.Mode != before.Mode || (before.Running && !after.Running))
                            throw new InvalidOperationException("Restore could not be verified.");
                        pending.Remove(before);
                    }
                    catch (Exception ex) { failures.Add($"Restore {before.Name}: {ex.Message}"); }
                }
                save(pending.ToArray());
                if (failures.Count > 0) throw new InvalidOperationException(string.Join(" ", failures));
            }

            private static void Validate(State[] records)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in records)
                    if (entry == null || !IsManagedService(entry.Name) || !seen.Add(entry.Name) ||
                        entry.Mode is not (ServiceStartMode.Automatic or ServiceStartMode.Manual))
                        throw new InvalidDataException("Invalid Acer service name or startup mode.");
            }
        }

        private sealed class WindowsServices : IServiceBackend
        {
            public IReadOnlyList<string> Installed()
            {
                var all = ServiceController.GetServices();
                try { return all.Select(sc => sc.ServiceName).Where(IsManagedService).ToArray(); }
                finally { foreach (var sc in all) sc.Dispose(); }
            }

            public State Read(string name) => ReadState(name);

            public static State ReadState(string name)
            {
                using var sc = new ServiceController { ServiceName = name };
                if ((sc.ServiceType & (ServiceType.Win32OwnProcess | ServiceType.Win32ShareProcess)) == 0)
                    throw new InvalidOperationException($"{name} is not a Windows user-mode service.");
                return sc.Status switch
                {
                    ServiceControllerStatus.Running => new(name, sc.StartType, true),
                    ServiceControllerStatus.Stopped => new(name, sc.StartType, false),
                    _ => throw new InvalidOperationException($"{name} is paused or changing state.")
                };
            }

            public void Stop(string name)
            {
                using var sc = new ServiceController { ServiceName = name };
                // Stop() alone recursively stops dependent services, potentially including PSSvc.
                sc.Stop(stopDependentServices: false);
                sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(5));
            }

            public void Start(string name)
            {
                using var sc = new ServiceController { ServiceName = name };
                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(5));
            }

            public void ChangeMode(string name, ServiceStartMode mode)
            {
                if (!IsManagedService(name)) throw new InvalidOperationException("Service is not managed.");
                // ChangeStartMode updates the live SCM configuration and reports a Win32_Service
                // result. Editing the service registry key directly could silently fail or go stale.
                using var service = new ManagementObject($"Win32_Service.Name='{name}'");
                object? result = service.InvokeMethod("ChangeStartMode", new object[] { mode.ToString() });
                if (result is not uint code || code != 0)
                    throw new InvalidOperationException($"ChangeStartMode({mode}) failed ({result ?? "no result"}).");
            }
        }

        public static void SaveState(bool isDebloated)
        {
            try
            {
                Configuration.ConfigurationService.Instance.Update(cfg =>
                {
                    cfg.General.AcerServicesDebloated = isDebloated;
                });
            }
            catch (Exception ex)
            {
                AppLogger.Log($"AcerServiceDebloater: Failed to write configuration state: {ex.Message}");
            }
        }

        /// <summary>Reads the JSON preference. Returns false if config cannot be loaded.</summary>
        public static bool GetSavedState()
        {
            try
            {
                return Configuration.ConfigurationService.Instance.GetCurrent().General.AcerServicesDebloated;
            }
            catch (Exception ex)
            {
                AppLogger.Log($"AcerServiceDebloater: Failed to read configuration state: {ex.Message}");
                return false;
            }
        }
    }
}
