using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;
using PreySense.Core.Driver;
using PreySense.Core.Hardware;
using PreySense.Core.Services;
using PreySense.Frontend.Services;
using PreySense.Helpers;
using PreySense.Mode;

namespace PreySense.Frontend.ViewModels
{
    public partial class MainViewModel
    {
        private bool _sessionHooksAttached;
        private bool _isRestoringSession;
        private readonly TaskCompletionSource _applicationReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void NotifyApplicationReady() => _applicationReady.TrySetResult();

        private void AttachSessionLifecycleHooks()
        {
            if (_sessionHooksAttached)
                return;

            SystemEvents.PowerModeChanged += OnSystemPowerModeChanged;
            SystemEvents.SessionEnding += OnSessionEnding;
            _sessionHooksAttached = true;
        }

        private void DetachSessionLifecycleHooks()
        {
            if (!_sessionHooksAttached)
                return;

            SystemEvents.PowerModeChanged -= OnSystemPowerModeChanged;
            SystemEvents.SessionEnding -= OnSessionEnding;
            _sessionHooksAttached = false;
        }

        private void LoadSessionPreferences(PreySense.Core.Configuration.PreySenseConfig? snapshot = null)
        {
            try
            {
                var cfg = snapshot ?? PreySense.Core.Configuration.ConfigurationService.Instance.GetSnapshot();

                byte mode = (byte)Math.Clamp((int)cfg.Session.ActivePowerMode, 0, 6);
                if (mode is 0 or 1 or 4 or 5 or 6)
                {
                    ActivePowerMode = mode;
                    UpdateModeName(mode);
                }

                IsAutoRefreshRateEnabled = cfg.Display.AutoRefreshRate;
                IsBatteryLimitEnabled = cfg.Battery.ChargeLimitEnabled;
                _usbChargingCutoffPercent = cfg.Battery.UsbPowerOffChargingCutoffPercent;
                IsAcerServicesDebloated = cfg.General.AcerServicesDebloated;

                _suppressPowerProfile = true;
                if (cfg.Session.AcPowerMode is 0 or 1 or 4 or 5 or 6)
                    AcPowerModeIndex = ProfileManager.SourceProfileIndex(cfg.Session.AcPowerMode);
                BatteryPowerModeIndex = cfg.Session.BatteryPowerMode is 0 or 1 or 4 or 5 or 6
                    ? ProfileManager.SourceProfileIndex(cfg.Session.BatteryPowerMode)
                    : ProfileManager.SourceProfileIndex(ProfileManager.DefaultBatterySourceMode);

                IsBatteryEnergySaverEnabled = cfg.Battery.BatteryEnergySaver;

                _suppressPowerProfile = false;
            }
            catch (Exception ex)
            {
                _suppressPowerProfile = false;
                AppLogger.Log($"LoadSessionPreferences: {ex.Message}");
            }
        }

        private bool SessionSettingsDiffer(PreySense.Core.Configuration.PreySenseConfig cfg) =>
            (ProfileManager.IsSupportedMode(ActivePowerMode) && cfg.Session.ActivePowerMode != ActivePowerMode) ||
            cfg.Display.AutoRefreshRate != IsAutoRefreshRateEnabled ||
            cfg.Battery.ChargeLimitEnabled != IsBatteryLimitEnabled ||
            cfg.General.AcerServicesDebloated != IsAcerServicesDebloated ||
            cfg.Session.AcPowerMode != ProfileManager.SourceProfileMode(AcPowerModeIndex) ||
            cfg.Session.BatteryPowerMode != ProfileManager.BatterySourceProfileModeOrDefault(BatteryPowerModeIndex) ||
            cfg.Battery.BatteryEnergySaver != IsBatteryEnergySaverEnabled;

        public void PersistSessionSettings(bool includeLighting = true)
        {
            if (_disposed || _isRestoringSession)
                return;

            try
            {
                var configService = PreySense.Core.Configuration.ConfigurationService.Instance;
                var snap = configService.GetSnapshot();
                if (SessionSettingsDiffer(snap) || !File.Exists(configService.ConfigPath))
                {
                    configService.Update(cfg =>
                    {
                        // An unreadable mode (0xFF) is a UI state, not a serializable profile.
                        // Keep the last valid mode so unrelated changes still pass validation.
                        if (ProfileManager.IsSupportedMode(ActivePowerMode))
                            cfg.Session.ActivePowerMode = ActivePowerMode;
                        cfg.Display.AutoRefreshRate = IsAutoRefreshRateEnabled;
                        cfg.Battery.ChargeLimitEnabled = IsBatteryLimitEnabled;
                        cfg.General.AcerServicesDebloated = IsAcerServicesDebloated;
                        cfg.Session.AcPowerMode = ProfileManager.SourceProfileMode(AcPowerModeIndex);
                        cfg.Session.BatteryPowerMode = ProfileManager.BatterySourceProfileModeOrDefault(BatteryPowerModeIndex);
                        cfg.Battery.BatteryEnergySaver = IsBatteryEnergySaverEnabled;
                    });
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log($"PersistSessionSettings: {ex.Message}");
            }

            if (includeLighting)
                SaveLightingSettings();
        }


        private async Task InitializeSessionAsync()
        {
            await _applicationReady.Task;
            if (_disposed) return;
            _ = ApplyStartupLightingAsync();
            if (_disposed) return;
            await RestoreSessionSettingsAsync("startup");
            if (_disposed)
                return;
            int batteryLimit = IsBatteryLimitEnabled ? 1 : 0;

            await Task.Run(() =>
            {
                try { batteryLimit = _hw.GetBatteryChargeLimit(); } catch { }
            });

            if (_disposed)
                return;

            await _dispatcher.InvokeAsync(() =>
            {
                if (_disposed)
                    return;

                IsBatteryLimitEnabled = batteryLimit == 1;
            });

            if (!_startupDisplayDiscoveryStarted)
                TriggerDisplayStateRefresh();
        }

        public async Task RestoreSessionSettingsAsync(string reason)
        {
            if (_disposed)
                return;

            bool gateHeld = false;
            try
            {
                if (!await TryEnterModeSwitchGateAsync()) return;
                gateHeld = true;
                _sourceDuringRestore = null;
                _isRestoringSession = true;
                AppLogger.Log($"Restoring PreySense session settings ({reason}).");
                byte mode = ActivePowerMode;
                PowerSourceKind source = PowerSourceKind.Unknown;
                string restoreWarning = string.Empty;
                await Task.Run(() =>
                {
                    try
                    {
                        source = _hw.GetPowerSource();
                    }
                    catch
                    {
                    }

                    if (source == PowerSourceKind.Unknown)
                    {
                        restoreWarning = "Power source: N/A. Source-specific settings were not applied.";
                        return;
                    }
                    mode = source == PowerSourceKind.Battery
                        ? ProfileManager.BatterySourceProfileModeOrDefault(BatteryPowerModeIndex)
                        : ProfileManager.SourceProfileMode(AcPowerModeIndex);
                    if (IsBatteryEnergySaverEnabled)
                        PowerLimitController.SetEnergySaverOnBattery(true);

                    if (!string.Equals(reason, "startup", StringComparison.OrdinalIgnoreCase))
                        ApplySavedLighting();
                    (mode, restoreWarning) = ApplyPersistedHardwareSettings(mode);
                    if (string.Equals(reason, "startup", StringComparison.OrdinalIgnoreCase))
                        ApplyStartupBatteryRefreshRate();
                });

                if (string.Equals(reason, "resume", StringComparison.OrdinalIgnoreCase) && OverlayBridge.ShouldRun)
                    await _dispatcher.InvokeAsync(OverlayBridge.StartIfNeeded);

                await _dispatcher.InvokeAsync(() =>
                {
                    if (_disposed)
                        return;
                    // Power events received while the previous profile was being restored
                    // already queued the correct follow-up switch behind this gate.
                    var latestSource = _sourceDuringRestore ?? source;
                    UpdatePowerSourceState(latestSource);
                    ActivePowerMode = mode;
                    UpdateModeName(mode);
                    NotifyModeSelectionsChanged();
                    if (latestSource == PowerSourceKind.Unknown) { DiagnosticMessage = restoreWarning; return; }
                    bool onAc = latestSource == PowerSourceKind.Ac;
                    _lastAcState = onAc;
                    ApplyAutoRefreshForPower(onAc);
                    DiagnosticMessage = reason.Equals("startup", StringComparison.OrdinalIgnoreCase)
                        ? "Saved settings applied."
                        : "Saved settings reapplied after wake.";
                    if (!string.IsNullOrEmpty(restoreWarning))
                        DiagnosticMessage = "Some settings could not be restored: " + restoreWarning;
                });
            }
            catch (Exception ex)
            {
                AppLogger.Log($"RestoreSessionSettingsAsync ({reason}): {ex.Message}");
                await _dispatcher.InvokeAsync(() =>
                {
                    if (!_disposed) DiagnosticMessage = $"Could not restore settings: {ex.Message}";
                });
            }
            finally
            {
                if (gateHeld)
                {
                    _isRestoringSession = false;
                    _sourceDuringRestore = null;
                    ExitModeSwitchGate();
                    if (!_disposed && reason.Equals("resume", StringComparison.OrdinalIgnoreCase))
                        await RefreshGpuClockTuningAsync();
                }
            }
        }

        private (byte Mode, string Warning) ApplyPersistedHardwareSettings(byte mode)
        {
            var failures = new System.Collections.Generic.List<string>();
            var restored = RestoreSavedPowerMode(mode, allowGpuClockReplay: false);
            if (!restored.Success) failures.Add("Power profile: " + restored.Status);
            if (_hw.TryGetPowerMode(out byte confirmedMode) && ProfileManager.IsSupportedMode(confirmedMode))
                mode = confirmedMode;
            else if (!restored.Success)
                mode = byte.MaxValue;
            if (ProfileManager.IsSupportedMode(mode))
            {
                TauSeconds = TauForMode(mode);
                if (!ApplyCpuSchedulingOrBoostForMode(mode, out string? cpuFailure) && !string.IsNullOrEmpty(cpuFailure))
                    failures.Add(cpuFailure);
            }
            RestoreFanMode();

            _hw.SetBatteryChargeLimit(IsBatteryLimitEnabled ? 1 : 0);
            try { ApplyUsbChargingCutoff(_usbChargingCutoffPercent); }
            catch (Exception ex) { failures.Add(ex.Message); }
            _hw.SetKbdBacklightTimeoutSeconds(KbdTimeoutSeconds);
            string warning = string.Join("; ", failures);
            if (failures.Count > 0) AppLogger.Log("Settings restore partial: " + warning);
            return (mode, warning);
        }

        private void ApplyStartupBatteryRefreshRate()
        {
            if (!IsAutoRefreshRateEnabled)
                return;

            bool onBattery = false;
            int hz = 0;
            try
            {
                onBattery = _hw.GetPowerSource() == PowerSourceKind.Battery;
                hz = _hw.GetDisplayRefreshRate();
            }
            catch
            {
                return;
            }

            if (onBattery && hz != 60)
                _hw.SetDisplayRefreshRate(60);
        }

        private void OnSystemPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.Resume)
                return;

            PreySense.Core.Services.CpuUsageMonitor.InvalidateBaseline();
            PreySense.Core.Services.TelemetryCoordinator.InvalidateCurrentSnapshot();
            TriggerDisplayStateRefresh();

            _ = App.Current?.Dispatcher.InvokeAsync(async () =>
            {
                if (_disposed)
                    return;
                await RestoreSessionSettingsAsync("resume");
            });
        }

        private void OnSessionEnding(object sender, SessionEndingEventArgs e)
        {
            PersistSessionSettings();
        }
    }
}
