using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;
using PreySense.Core.Configuration;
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
        private readonly bool _pilot = InstallationProfile.Current.IsPilot;
        private readonly bool _firstPilotRun = InstallationProfile.Current.IsFirstPilotRun;
        private bool _readingPilotState = InstallationProfile.Current.IsPilot;
        private bool _preserveSavedMode;
        private bool _preserveSavedChargeLimit;
        private readonly TaskCompletionSource _applicationReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void NotifyApplicationReady() => _applicationReady.TrySetResult();

        // Reading another app's live values must not replace the user's preferences
        // when the shell saves on close. Explicit changes make the fields writable again.
        partial void OnActivePowerModeChanged(byte value) => _preserveSavedMode = false;
        partial void OnIsBatteryLimitEnabledChanged(bool value) => _preserveSavedChargeLimit = false;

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

        internal bool SessionSettingsDiffer(PreySense.Core.Configuration.PreySenseConfig cfg) =>
            (!_preserveSavedMode && ProfileManager.IsSupportedMode(ActivePowerMode) && cfg.Session.ActivePowerMode != ActivePowerMode) ||
            cfg.Display.AutoRefreshRate != IsAutoRefreshRateEnabled ||
            (!_preserveSavedChargeLimit && cfg.Battery.ChargeLimitEnabled != IsBatteryLimitEnabled) ||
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
                        if (!_preserveSavedMode && ProfileManager.IsSupportedMode(ActivePowerMode))
                            cfg.Session.ActivePowerMode = ActivePowerMode;
                        cfg.Display.AutoRefreshRate = IsAutoRefreshRateEnabled;
                        if (!_preserveSavedChargeLimit)
                            cfg.Battery.ChargeLimitEnabled = IsBatteryLimitEnabled;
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
            if (!_pilot) _ = ApplyStartupLightingAsync();
            if (_disposed) return;
            await RestoreSessionSettingsAsync("startup");
            if (_disposed || _pilot)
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

        internal readonly record struct PilotState(PowerSourceKind Source, byte Mode, bool? ChargeLimit);

        internal static PilotState ReadPilotState(IHardwareService hardware)
        {
            var source = PowerSourceKind.Unknown;
            byte mode = byte.MaxValue;
            bool? limit = null;
            try { source = hardware.GetPowerSource(); }
            catch (Exception ex) { AppLogger.Log($"Pilot power source unavailable: {ex.Message}"); }
            try
            {
                if (hardware.TryGetPowerMode(out byte live) && ProfileManager.IsSupportedMode(live))
                    mode = live;
            }
            catch (Exception ex) { AppLogger.Log($"Pilot operating mode unavailable: {ex.Message}"); }
            try
            {
                // ProductionHardwareService.GetBatteryChargeLimit returns a saved
                // preference. Query the existing Acer read endpoint for live state.
                int live = hardware is ProductionHardwareService production
                    ? production.Wmi.GetBatteryMode()
                    : hardware.GetBatteryChargeLimit();
                limit = live switch { 0 => false, 1 => true, _ => null };
            }
            catch (Exception ex) { AppLogger.Log($"Pilot charge limit unavailable: {ex.Message}"); }
            return new(source, mode, limit);
        }

        private void ObservePilotMode(byte mode, bool preservePreference)
        {
            bool unchanged = ActivePowerMode == mode;
            NotifyConfirmedPowerMode(mode, announce: false);
            _preserveSavedMode = preservePreference;
            // Firmware may reset XTU values on resume without changing the Acer mode.
            if (unchanged) OnPropertyChanged(nameof(ActivePowerMode));
        }

        internal void MergePilotObservation(PilotState live, bool seedPreferences,
            (int Ac, int Battery, bool Limit) before)
        {
            var source = _sourceDuringRestore ?? live.Source;
            UpdatePowerSourceState(source);
            _lastAcState = source == PowerSourceKind.Unknown ? null : source == PowerSourceKind.Ac;
            ObservePilotMode(live.Mode, preservePreference: !seedPreferences);

            // Seed only the observed source and never override an edit
            // made while the asynchronous device query was in flight.
            if (seedPreferences && source == live.Source && ProfileManager.IsSupportedMode(live.Mode) &&
                ((source == PowerSourceKind.Ac && AcPowerModeIndex == before.Ac) ||
                 (source == PowerSourceKind.Battery && BatteryPowerModeIndex == before.Battery)))
                RememberSourceProfile(live.Mode, source);

            if (live.ChargeLimit is bool limited && IsBatteryLimitEnabled == before.Limit &&
                !ToggleBatteryLimitCommand.IsRunning && !SetBatteryLimitPercentCommand.IsRunning)
            {
                IsBatteryLimitEnabled = limited;
                BatteryLimitPercent = limited ? 80 : 100;
                _preserveSavedChargeLimit = !seedPreferences;
            }
            AppLogger.Log($"Pilot observation: source={source}, mode=0x{live.Mode:X2}, " +
                $"charge limit={live.ChargeLimit?.ToString() ?? "unknown"}.");
        }

        private async Task ObservePilotSessionAsync(bool seedPreferences)
        {
            if (!await TryEnterModeSwitchGateAsync()) return;
            _readingPilotState = true;
            try
            {
                var before = (AcPowerModeIndex, BatteryPowerModeIndex, IsBatteryLimitEnabled);
                var live = await Task.Run(() => ReadPilotState(_hw));
                if (_disposed) return;
                await _dispatcher.InvokeAsync(() =>
                {
                    if (_disposed) return;
                    MergePilotObservation(live, seedPreferences, before);
                    if (seedPreferences) PersistSessionSettings(includeLighting: false);
                });
            }
            catch (Exception ex) { AppLogger.Error($"Pilot discovery failed: {ex.Message}"); }
            finally
            {
                _sourceDuringRestore = null;
                _readingPilotState = false;
                ExitModeSwitchGate();
            }
        }

        public async Task RestoreSessionSettingsAsync(string reason)
        {
            if (_disposed)
                return;

            if (_pilot && (string.Equals(reason, "startup", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(reason, "resume", StringComparison.OrdinalIgnoreCase)))
            {
                await ObservePilotSessionAsync(_firstPilotRun && string.Equals(reason, "startup", StringComparison.OrdinalIgnoreCase));
                return;
            }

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
                    bool sameMode = ActivePowerMode == mode;
                    ActivePowerMode = mode;
                    if (sameMode && source != PowerSourceKind.Unknown)
                        OnPropertyChanged(nameof(ActivePowerMode));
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
            byte requestedMode = mode;
            var restored = RestoreSavedPowerMode(mode, allowGpuClockReplay: false);
            if (!restored.Success) failures.Add("Power profile: " + restored.Status);
            if (_hw.TryGetPowerMode(out byte confirmedMode) && ProfileManager.IsSupportedMode(confirmedMode))
                mode = confirmedMode;
            else if (!restored.Success)
                mode = byte.MaxValue;
            if (ProfileManager.IsSupportedMode(mode))
            {
                TauSeconds = TauForMode(mode);
                if (restored.Success && mode == requestedMode)
                {
                    string? error = null;
                    try
                    {
                        if (!ApplyCpuSchedulingOrBoostForMode(mode, out string? cpuFailure))
                            error = cpuFailure ?? "Windows power settings could not be applied.";
                        else if (IsBatteryEnergySaverEnabled)
                            error = ApplyEnergySaverToMode(mode, true);
                    }
                    catch (Exception ex) { error = ex.Message; }
                    _windowsPlanRetryMode = error == null ? null : mode;
                    if (error != null)
                    {
                        string planWarning = PartialModeFailure(mode, error);
                        SetPowerPlanStatus(planWarning);
                        failures.Add(planWarning);
                    }
                }
                else
                {
                    // Both top modes can share a GUID. The correct plan alone does
                    // not prove we restored the confirmed mode's CPU settings.
                    _windowsPlanRetryMode = mode;
                    if (restored.Success)
                        failures.Add("The Acer mode changed during restore. Windows power settings were skipped.");
                }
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
