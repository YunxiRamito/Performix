using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PreySense.Core.Services;
using PreySense.Frontend.Services;

namespace PreySense.Frontend.ViewModels
{
    public partial class MainViewModel
    {
        // The switch tracks a restorable change, independently of live SCM status.
        // In particular an empty catalogue, or a manually disabled service, is not a backup.
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsAcerServicesEnabled))]
        public partial bool IsAcerServicesDebloated { get; set; }
        [ObservableProperty] public partial bool HasLegacyAcerServiceState { get; set; }
        [ObservableProperty] public partial string? AcerServiceError { get; set; }
        [ObservableProperty] public partial string DebloaterStatusText { get; set; } = string.Empty;
        public bool IsAcerServicesEnabled => !IsAcerServicesDebloated;
        public bool IsAcerServicePreview => _hw is MockHardwareService;
        private bool CanModifyAcerServices() => !_disposed && !IsAcerServicePreview;

        private void RefreshAcerServiceState()
        {
            IsAcerServicesDebloated = AcerServiceDebloater.HasPendingRestore();
            HasLegacyAcerServiceState = !IsAcerServicesDebloated && AcerServiceDebloater.GetSavedState();
            DebloaterStatusText = IsAcerServicesDebloated
                ? "Acer services: restore settings available"
                : "Acer services: no saved restore settings";
        }

        // Battery Care Limit
        [ObservableProperty] public partial bool IsBatteryLimitEnabled { get; set; } = true;
        [ObservableProperty] public partial int BatteryLimitPercent { get; set; } = 80;

        // Platform Features
        [ObservableProperty] public partial bool IsRunOnStartupEnabled { get; set; }
        [ObservableProperty] public partial bool IsBootSoundEnabled { get; set; }

        private int _startupPreferenceRevision;
        private int _startupPreferenceReads;
        private bool _startupPreferenceWriteInProgress;
        public bool CanChangeRunOnStartup => StartupTaskService.IsAvailable &&
            _startupPreferenceReads == 0 && !_startupPreferenceWriteInProgress;

        private Task? _startupPreferenceRefresh;
        internal Func<bool>? StartupPreferenceReader { get; set; }

        internal Task RefreshStartupPreferenceAsync()
        {
            if (_disposed || !StartupTaskService.IsAvailable) return Task.CompletedTask;
            // Opening Settings during initial discovery shares the active query.
            if (_startupPreferenceRefresh is { IsCompleted: false }) return _startupPreferenceRefresh;
            return _startupPreferenceRefresh = RefreshStartupPreferenceCoreAsync();
        }

        private async Task RefreshStartupPreferenceCoreAsync()
        {
            _startupPreferenceReads++;
            OnPropertyChanged(nameof(CanChangeRunOnStartup));
            try
            {
                int revision = _startupPreferenceRevision;
                var read = StartupPreferenceReader ?? StartupTaskService.ReconcileExistingTask;
                bool enabled = await Task.Run(read);
                if (!_disposed && revision == _startupPreferenceRevision) IsRunOnStartupEnabled = enabled;
            }
            catch (Exception ex) { AppLogger.Error($"Startup preference read failed: {ex}"); }
            finally
            {
                _startupPreferenceReads--;
                OnPropertyChanged(nameof(CanChangeRunOnStartup));
            }
        }

        [RelayCommand(CanExecute = nameof(CanModifyAcerServices))]
        public async Task ToggleAcerServicesDebloaterAsync(string[]? confirmedNames = null)
        {
            // Scripted previews can read local service status but must never change Windows.
            if (!CanModifyAcerServices() || ToggleAcerServicesDebloaterCommand.IsRunning) return;
            bool restoring = IsAcerServicesDebloated;
            IsBusy = true;
            AcerServiceError = null;
            DiagnosticMessage = restoring ? "Restoring Acer service settings..." : "Pausing Acer services...";
            try
            {
                bool success = await Task.Run(() => restoring
                    ? AcerServiceDebloater.EnableAndStartAll()
                    : AcerServiceDebloater.StopAndDisableAll(confirmedNames));
                if (!success)
                    AcerServiceError = AcerServiceDebloater.LastError ?? string.Empty;
            }
            catch (Exception ex)
            {
                AcerServiceError = ex.Message;
            }
            finally
            {
                // Even a partial failure can leave a valid snapshot. Keep restore available
                // for a retry and never claim a failed operation completed successfully.
                RefreshAcerServiceState();
                DiagnosticMessage = AcerServiceError is null
                    ? (restoring ? "Acer service settings restored" : "Acer services paused")
                    : $"Could not update Acer services. {AcerServiceError}";
                IsBusy = false;
            }
        }

        [RelayCommand]
        public async Task ToggleRunOnStartupAsync()
        {
            if (_disposed || !StartupTaskService.IsAvailable) return;
            _startupPreferenceRevision++;
            _startupPreferenceWriteInProgress = true;
            OnPropertyChanged(nameof(CanChangeRunOnStartup));
            try
            {
                bool enable = IsRunOnStartupEnabled;
                var result = await Task.Run(() =>
                {
                    bool success = StartupTaskService.SetStartupEnabled(enable);
                    // Recorded either way: the user stated a preference, so a failed task
                    // operation must not be "fixed" by turning the feature back on later.
                    StartupTaskService.RecordStartupChoice(enable);
                    // Create already verifies XML readback; a successful delete is serialized with repair.
                    return (success, enabled: success ? enable : StartupTaskService.IsStartupEnabled());
                });
                if (_disposed) return;
                IsRunOnStartupEnabled = result.enabled;
                bool success = result.success && result.enabled == enable;
                if (success)
                {
                    DiagnosticMessage = enable ? "Run on Startup: Enabled (Elevated Task)" : "Run on Startup: Disabled";
                }
                else
                {
                    IsRunOnStartupEnabled = result.enabled;
                    DiagnosticMessage = "Startup config failed: check permissions";
                }
            }
            catch (Exception ex)
            {
                DiagnosticMessage = $"Startup config failed: {ex.Message}";
            }
            finally
            {
                _startupPreferenceWriteInProgress = false;
                OnPropertyChanged(nameof(CanChangeRunOnStartup));
            }
        }

        [RelayCommand]
        public async Task ToggleBootSoundAsync()
        {
            if (_disposed) return;
            bool enabled = !IsBootSoundEnabled;
            try
            {
                await Task.Run(() => _hw.SetBootSound(enabled));
                if (_disposed) return;
                IsBootSoundEnabled = enabled;
                DiagnosticMessage = enabled ? "Predator Boot Sound & Animation: Enabled" : "Predator Boot Sound: Muted";
            }
            catch (Exception ex) { DiagnosticMessage = $"Boot sound update failed: {ex.Message}"; }
        }

        [RelayCommand]
        public async Task ToggleBatteryLimitAsync()
        {
            if (_disposed) return;
            bool enabled = !IsBatteryLimitEnabled;
            try
            {
                await Task.Run(() => _hw.SetBatteryChargeLimit(enabled ? 1 : 0));
                if (_disposed) return;
                IsBatteryLimitEnabled = enabled;
                BatteryLimitPercent = enabled ? 80 : 100;
                DiagnosticMessage = enabled ? "Battery Care Limit Active (80%)" : "Battery Charge Limit Disabled (100%)";
            }
            catch (Exception ex) { DiagnosticMessage = $"Battery limit update failed: {ex.Message}"; }
        }

        [RelayCommand]
        public async Task SetBatteryLimitPercentAsync(object? param)
        {
            int percent = param switch
            {
                int i => i,
                double d => (int)Math.Round(d),
                string s when int.TryParse(s, out int parsed) => parsed,
                _ => 80
            };

            if (_disposed) return;
            bool enable = percent <= 80;
            try
            {
                await Task.Run(() => _hw.SetBatteryChargeLimit(enable ? 1 : 0));
                if (_disposed) return;
                BatteryLimitPercent = percent;
                IsBatteryLimitEnabled = enable;
                DiagnosticMessage = enable ? $"Battery Care Limit: {percent}% (Preserving Health)" : "Battery Charge Limit: 100% (Full Capacity)";
            }
            catch (Exception ex) { DiagnosticMessage = $"Battery limit update failed: {ex.Message}"; }
        }

    }
}
