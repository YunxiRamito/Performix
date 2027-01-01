using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PreySense.Core.Driver;
using PreySense.Core.Hardware;
using PreySense.Core.Services;
using PreySense.Frontend.Views;
using PreySense.Mode;

namespace PreySense.Frontend.ViewModels
{
    public partial class MainViewModel
    {
        private int _energySaverRevision;
        private byte? _windowsPlanRetryMode;
        private int _planCheckVersion;
        private byte? _checkingPlanForMode;
        internal Func<byte, bool>? PowerPlanMatchesTestExecutor { get; set; }
        private readonly object _modeSwitchLock = new();
        private readonly SemaphoreSlim _modeSwitchGate = new(1, 1);
        // A single token owns the leading click and every trailing tick until the burst ends.
        // A request object distinguishes repeated choices such as Turbo → Quiet → Turbo.
        private sealed record ModeSelection(byte Mode, PowerSourceKind Source);
        private CancellationTokenSource? _modeSwitchTrailingCts;
        private ModeSelection? _pendingSelection;
        private ModeSelection? _queuedSourceProfile;
        private PowerSourceKind? _sourceDuringRestore;
        private byte? _immediateMode;
        private byte _lastAppliedHardwareMode = 0xFF;
        internal Action<byte, string>? ModeToastPresenter { get; set; }

        internal void NotifyConfirmedPowerMode(byte mode, bool announce = true)
        {
            ActivePowerMode = mode;
            UpdateModeName(mode);
            NotifyModeSelectionsChanged();
            if (!announce) return;
            if (ModeToastPresenter is { } presenter) presenter(mode, GetModeTitle(mode));
            else ModeToastWindow.ShowConfirmedMode(mode, GetModeTitle(mode));
        }

        /// <summary>Firmware-reported operating mode (pipe first), never the optimistic UI value.</summary>
        internal bool TryGetPowerMode(out byte mode) => _hw.TryGetPowerMode(out mode);

        // Power Profiles (0=Quiet, 1=Balanced, 4=Performance, 5=Turbo, 6=Eco)
        [ObservableProperty] private byte _activePowerMode = 0x01; // Balanced
        [ObservableProperty] private string _powerModeName = "Balanced";
        [ObservableProperty] private string _activeModeWattageInfo = "PL1: 55W | PL2: 115W (Factory EC)";

        // Highlight a click immediately, but never persist the preview as a hardware readback.
        public bool IsEcoActive => PeekPendingOrActiveMode() == 6;
        public bool IsQuietActive => PeekPendingOrActiveMode() == 0;
        public bool IsBalancedActive => PeekPendingOrActiveMode() == 1;
        public bool IsPerformActive => PeekPendingOrActiveMode() == 4;
        public bool IsTurboActive => PeekPendingOrActiveMode() == 5;
        public bool IsEcoOrQuietActive => IsAcConnected ? IsQuietActive : (IsEcoActive || IsQuietActive);
        public string EcoOrQuietModeName => Services.LocalizationService.Translate(IsAcConnected ? "Quiet" : "Eco");
        public string EcoOrQuietModeParam => IsAcConnected ? "0" : "6";

        public IReadOnlyList<string> SourceProfileNames => ProfileManager.SourceProfileNames;

        [ObservableProperty] private int _acPowerModeIndex = ProfileManager.SourceProfileIndex(0x01);
        [ObservableProperty] private int _batteryPowerModeIndex = ProfileManager.SourceProfileIndex(0x06);
        [ObservableProperty] private bool _isBatteryEnergySaverEnabled;

        private bool _suppressPowerProfile;

        // CPU Boost Mode — Windows PERFBOOSTMODE 0–6 (default Enabled)
        [ObservableProperty] private int _cpuBoostMode = 1;
        [ObservableProperty] private string _cpuBoostModeName = "Enabled";

        [RelayCommand(AllowConcurrentExecutions = true)]
        public async Task SetModeAsync(object? modeParam)
        {
            byte mode = modeParam switch
            {
                byte b => b,
                int i when i is >= 0 and <= 255 => (byte)i,
                string s when byte.TryParse(s, out byte parsed) => parsed,
                _ => 0xFF
            };
            if (_disposed || !ProfileManager.IsSupportedMode(mode)) return;
            // A plan can be changed outside Performix while the EC stays in the same
            // mode. A duplicate selection should neither start an EC cooldown nor
            // overwrite the source preferences when the plan already matches.
            if (_pendingSelection == null && ActivePowerMode == mode && _windowsPlanRetryMode != mode)
            {
                if (_checkingPlanForMode == mode) return;
                if (_modeSwitchGate.CurrentCount != 0)
                {
                    if (!await TryEnterModeSwitchGateAsync()) return;
                    try
                    {
                        if (_pendingSelection == null && _queuedSourceProfile == null && ActivePowerMode == mode)
                            await CheckCurrentModePlanAsync(mode);
                    }
                    finally { ExitModeSwitchGate(); }
                    return;
                }
            }
            bool applyNow;
            CancellationToken token;
            lock (_modeSwitchLock)
            {
                // An immediate switch may be leaving the current mode. Clicking that
                // mode again while the gate is held is a valid request to return to it.
                if (_pendingSelection?.Mode == mode) return;
                Interlocked.Increment(ref _planCheckVersion);
                _pendingSelection = new(mode, _currentPowerSource);
                applyNow = _modeSwitchTrailingCts == null;
                token = (_modeSwitchTrailingCts ??= new CancellationTokenSource()).Token;
            }

            NotifyModeSelectionsChanged();
            DiagnosticMessage = $"Switching to {GetModeTitle(mode)}...";
            if (!applyNow) return;

            ScheduleTrailingModeApply(token);
            await ApplyPendingModeAsync(token, trailing: false);
        }

        /// <summary>
        /// First click applies immediately. Further clicks only update the pending mode;
        /// after the EC settle window the last pending mode is applied once (timer does not reset).
        /// </summary>
        private void ScheduleTrailingModeApply(CancellationToken token)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(AcerOperatingModeTiming.TransitionDelay, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                // W11: the apply chain writes observable/bound state and raises toasts, so run it on
                // the UI dispatcher instead of the thread pool.
                var trailingOperation = _dispatcher.InvokeAsync(() => ApplyPendingModeAsync(token, trailing: true));
                await trailingOperation.Task.Unwrap();
            });
        }

        private async Task ApplyPendingModeAsync(CancellationToken token, bool trailing)
        {
            if (token.IsCancellationRequested || !await TryEnterModeSwitchGateAsync(token)) return;
            try
            {
                ModeSelection selection;
                lock (_modeSwitchLock)
                {
                    // An immediate request can cancel a waiting click and start another
                    // burst before this waiter acquires the gate. Never steal that burst.
                    if (token.IsCancellationRequested) return;
                    if (_pendingSelection is null)
                    {
                        EndModeSelectionLocked();
                        return;
                    }
                    selection = _pendingSelection;
                }

                bool alreadyApplied = trailing && selection.Mode == _lastAppliedHardwareMode &&
                    selection.Mode == ActivePowerMode && _windowsPlanRetryMode != selection.Mode;
                bool applied = alreadyApplied
                    ? await CheckCurrentModePlanAsync(selection.Mode, token)
                    : await ApplyModeSwitchCoreAsync(selection.Mode, persistSession: false);
                _lastAppliedHardwareMode = applied ? selection.Mode : (byte)0xFF;
                if (applied && !token.IsCancellationRequested)
                {
                    RememberSourceProfile(selection.Mode, selection.Source);
                    PersistSessionSettings(includeLighting: false);
                }

                bool reschedule;
                lock (_modeSwitchLock)
                {
                    if (token.IsCancellationRequested) return;
                    if (ReferenceEquals(_pendingSelection, selection))
                        _pendingSelection = null;
                    reschedule = trailing && (applied || _pendingSelection != null);
                    if (trailing && !reschedule) EndModeSelectionLocked();
                }
                NotifyModeSelectionsChanged();
                if (reschedule) ScheduleTrailingModeApply(token);
            }
            finally { ExitModeSwitchGate(); }
        }

        internal bool IsModeSelectionPending()
        {
            lock (_modeSwitchLock)
                return _modeSwitchTrailingCts != null;
        }

        // A cooldown with no queued click is idle. Never show a progress bar for it.
        public byte? PendingPowerMode => _pendingSelection?.Mode ?? _immediateMode;
        internal byte PeekPendingOrActiveMode() => PendingPowerMode ?? ActivePowerMode;

        /// <summary>
        /// Chassis / turbo key order on AC and battery:
        /// Eco → Quiet → Balanced → Performance → Turbo → Eco.
        /// </summary>
        internal byte CyclePerformanceMode(byte current) => current switch
        {
            0x06 => 0x00, // Eco → Quiet
            0x00 => 0x01, // Quiet → Balanced
            0x01 => 0x04, // Balanced → Performance
            0x04 => 0x05, // Performance → Turbo
            0x05 => 0x06, // Turbo → Eco
            _ => 0x01
        };

        internal async Task ApplyModeSwitchAsync(byte mode, bool applyCustomLimits = true)
        {
            CancelPendingModeSwitch();
            if (!await TryEnterModeSwitchGateAsync()) return;
            try { await ApplyImmediateModeUnderGateAsync(mode, applyCustomLimits); }
            finally { ExitModeSwitchGate(); }
        }

        // A matching readback can also follow a failed write. Capture this operation's
        // outcome and status before another request can enter the mode-switch gate.
        internal async Task<(bool Applied, byte ActiveMode, string Status)> ApplyExplicitModeSwitchAsync(
            byte mode, CancellationToken cancellationToken = default)
        {
            if (!ProfileManager.IsSupportedMode(mode))
                return (false, ActivePowerMode, "Unsupported power mode.");
            if (cancellationToken.IsCancellationRequested)
                return (false, ActivePowerMode, "The mode switch was cancelled.");

            PowerSourceKind source = _currentPowerSource;
            CancelPendingModeSwitch();
            if (!await TryEnterModeSwitchGateAsync(cancellationToken))
                return (false, ActivePowerMode, cancellationToken.IsCancellationRequested
                    ? "The mode switch was cancelled." : "Performix is shutting down.");
            try
            {
                bool applied = ActivePowerMode == mode && _windowsPlanRetryMode != mode
                    ? await CheckCurrentModePlanAsync(mode, cancellationToken, explicitRequest: true)
                    : await ApplyImmediateModeUnderGateAsync(mode, applyCustomLimits: true, persistSession: false);
                if (applied)
                {
                    RememberSourceProfile(mode, source);
                    PersistSessionSettings(includeLighting: false);
                }
                return (applied, ActivePowerMode, DiagnosticMessage);
            }
            finally { ExitModeSwitchGate(); }
        }

        private async Task<bool> ApplyImmediateModeUnderGateAsync(byte mode, bool applyCustomLimits, bool persistSession = true)
        {
            _immediateMode = mode;
            try
            {
                NotifyModeSelectionsChanged();
                bool applied = await ApplyModeSwitchCoreAsync(mode, applyCustomLimits, persistSession);
                _lastAppliedHardwareMode = applied ? mode : (byte)0xFF;
                return applied;
            }
            finally
            {
                // A click received during the await owns its own timer and is waiting
                // for us to release the gate. Only retire this request's preview.
                _immediateMode = null;
                NotifyModeSelectionsChanged();
            }
        }

        private void EndModeSelectionLocked()
        {
            _modeSwitchTrailingCts?.Cancel();
            _modeSwitchTrailingCts?.Dispose();
            _modeSwitchTrailingCts = null;
            _pendingSelection = null;
        }

        private void CancelPendingModeSwitch()
        {
            Interlocked.Increment(ref _planCheckVersion);
            bool hadPreview;
            lock (_modeSwitchLock)
            {
                hadPreview = _pendingSelection != null;
                EndModeSelectionLocked();
            }
            if (hadPreview && !_disposed) NotifyModeSelectionsChanged();
        }

        /// <summary>
        /// Acquire the mode-switch gate, or return false if PreySense is shutting down /
        /// the semaphore was already disposed. Callers must pair a true result with
        /// <see cref="ExitModeSwitchGate"/>.
        /// </summary>
        private async Task<bool> TryEnterModeSwitchGateAsync(CancellationToken cancellationToken = default)
        {
            if (_disposed) return false;
            try
            {
                await _modeSwitchGate.WaitAsync(cancellationToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }

            if (_disposed || cancellationToken.IsCancellationRequested)
            {
                ExitModeSwitchGate();
                return false;
            }

            return true;
        }

        private void ExitModeSwitchGate()
        {
            try { _modeSwitchGate.Release(); }
            catch (ObjectDisposedException) { }
            catch (SemaphoreFullException) { }
        }

        /// <summary>
        /// Cancel trailing work, wait out any in-flight holder, then dispose the gate so
        /// shutdown cannot race WaitAsync/Release on a torn-down semaphore.
        /// </summary>
        private void DrainAndDisposeModeSwitchGate()
        {
            CancelPendingModeSwitch();
            try
            {
                if (_modeSwitchGate.Wait(TimeSpan.FromSeconds(3)))
                    _modeSwitchGate.Release();
            }
            catch (ObjectDisposedException) { }
            catch (SemaphoreFullException) { }

            try { _modeSwitchGate.Dispose(); }
            catch (ObjectDisposedException) { }
        }

        /// <returns>False when the Acer mode was not applied (caller must not mark it as last-applied).</returns>
        private async Task<bool> ApplyModeSwitchCoreAsync(byte mode, bool applyCustomLimits = true, bool persistSession = true)
        {
            if (!ProfileManager.IsSupportedMode(mode)) return false;
            try
            {
                return await ApplyModeAndSettingsAsync(mode, applyCustomLimits, persistSession);
            }
            finally
            {
                // The firmware can change clocks even if a later tuning step fails.
                if (!_disposed && GpuClockTuningState is not null)
                    await RefreshGpuClockTuningAsync();
            }
        }

        private async Task<bool> ApplyModeAndSettingsAsync(byte mode, bool applyCustomLimits, bool persistSession)
        {
            // A prior attempt may already have changed the EC. Recheck before retrying
            // only Windows settings, so an external mode change cannot redirect a write.
            if (_windowsPlanRetryMode == mode && ActivePowerMode == mode)
            {
                bool repaired = await CheckCurrentModePlanAsync(mode);
                if (repaired && persistSession) PersistSessionSettings();
                return repaired;
            }

            // Hold fan writes on both sides of the switch: firmware re-applies its own fan policy.
            SuspendFanWritesForModeSwitch();
            if (applyCustomLimits && (IsHardwareTuningEnabled || HasSavedGpuClockOffsets(mode)))
            {
                IsBusy = true;
                try
                {
                    var result = await Task.Run(() => RestoreSavedPowerMode(mode));
                    if (!result.Success) throw new InvalidOperationException(result.Status);
                    DiagnosticMessage = result.Status;
                }
                catch (Exception ex)
                {
                    DiagnosticMessage = $"Could not apply automatic tuning: {ex.Message}";
                    await RefreshModeAfterFailedSwitchAsync();
                    return false;
                }
                finally { IsBusy = false; }
            }
            else
            {
                bool changed;
                try { changed = await Task.Run(() => _hw.SetPowerMode(mode)); }
                catch (Exception ex)
                {
                    AppLogger.Error($"Acer mode switch failed: {ex}");
                    DiagnosticMessage = $"Could not switch Acer mode: {ex.Message}";
                    Services.InfoWindowService.ShowFailure("模式切换失败", ex.Message);
                    await RefreshModeAfterFailedSwitchAsync();
                    return false;
                }
                if (!changed)
                {
                    // No optimistic UI: put the selection back on the firmware-reported mode.
                    var detail = _hw is PreySense.Frontend.Services.ProductionHardwareService production
                        ? production.LastPowerModeStatus
                        : null;
                    DiagnosticMessage = string.IsNullOrWhiteSpace(detail)
                        ? "Could not switch Acer mode."
                        : Services.LocalizationService.Format("Could not switch Acer mode: {0}", detail);
                    Services.InfoWindowService.ShowFailure("模式切换失败", detail ?? DiagnosticMessage);
                    await RefreshModeAfterFailedSwitchAsync();
                    return false;
                }
                DiagnosticMessage = $"{GetModeTitle(mode)} mode selected.";
            }
            return await CompleteConfirmedModeAsync(mode, persistSession);
        }

        // Called only under the mode gate. An intervening request can retire the
        // asynchronous probe before it reaches the first Windows write.
        private async Task<bool> CheckCurrentModePlanAsync(byte mode, CancellationToken token = default,
            bool explicitRequest = false)
        {
            int version = Volatile.Read(ref _planCheckVersion);
            bool Stale() => _disposed || token.IsCancellationRequested || ActivePowerMode != mode ||
                            version != Volatile.Read(ref _planCheckVersion);
            _checkingPlanForMode = mode;
            try
            {
                bool matches = _windowsPlanRetryMode != mode && await Task.Run(() =>
                {
                    if (PowerPlanMatchesTestExecutor is { } probe) return probe(mode);
                    if (_hw is not Services.ProductionHardwareService || PowerPlanTestExecutor != null) return true;
                    return ModePowerPlans.TryResolve(mode, out var target, out _) &&
                           ModePowerPlans.ActiveScheme() == target;
                });
                if (Stale()) return false;
                if (matches && !explicitRequest) return true;
                bool confirmed = await Task.Run(() => _hw.TryGetPowerMode(out byte actual) && actual == mode);
                if (Stale()) return false;
                if (!confirmed)
                {
                    DiagnosticMessage = Services.LocalizationService.Translate("The active power mode changed. Try again.");
                    return false;
                }
                DiagnosticMessage = $"{GetModeTitle(mode)} mode selected.";
                return matches || await CompleteConfirmedModeAsync(mode, persistSession: false, retryOnly: true);
            }
            catch (Exception ex)
            {
                if (!Stale()) DiagnosticMessage = ex.Message;
                return false;
            }
            finally { _checkingPlanForMode = null; }
        }

        // Caller owns the mode gate. The EC has already committed. Even a failed
        // Windows plan change must leave the UI and fan policy on the actual mode.
        private async Task<bool> CompleteConfirmedModeAsync(byte mode, bool persistSession, bool retryOnly = false)
        {
            if (_disposed) return false;
            string? error = null;
            try
            {
                if (!await ApplyCpuSchedulingOrBoostForModeAsync(mode))
                    error = DiagnosticMessage ?? "Windows power settings could not be applied.";
                else if (!_disposed && IsBatteryEnergySaverEnabled)
                    error = await Task.Run(() => ApplyEnergySaverToMode(mode, true));
            }
            catch (Exception ex) { error = ex.Message; }
            if (_disposed) return false;

            _windowsPlanRetryMode = error == null ? null : mode;
            bool sameMode = ActivePowerMode == mode;
            NotifyConfirmedPowerMode(mode, announce: error == null);
            if (sameMode) OnPropertyChanged(nameof(ActivePowerMode));
            if (!retryOnly)
            {
                // Firmware reapplies its own fan and lighting policy on a switch.
                SuspendFanWritesForModeSwitch();
                await Task.Run(RestoreFanMode).ConfigureAwait(true);
                ScheduleHotkeyLightingRestoreAfterModeSwitch();
            }
            if (error != null)
            {
                DiagnosticMessage = PartialModeFailure(mode, error);
                SetPowerPlanStatus(DiagnosticMessage);
                if (_hw is Services.ProductionHardwareService)
                    Services.InfoWindowService.ShowWarning(GetModeTitle(mode), DiagnosticMessage);
                return false;
            }
            if (persistSession) PersistSessionSettings();
            return true;
        }

        private string PartialModeFailure(byte mode, string error) =>
            Services.LocalizationService.Format("{0} mode is active, but Windows power settings were not fully applied. {1}",
                GetModeTitle(mode), Services.LocalizationService.Translate(error));

        private async Task RefreshModeAfterFailedSwitchAsync()
        {
            byte? actual = null;
            try { actual = await Task.Run(() => _hw.TryGetPowerMode(out byte current) ? (byte?)current : null); }
            catch (Exception ex) { AppLogger.Error($"Could not read Acer mode after failed switch: {ex}"); }
            ActivePowerMode = actual ?? 0xFF;
            UpdateModeName(ActivePowerMode);
            NotifyModeSelectionsChanged();
            // A rejected clock/limit write may have followed a successful mode switch.
            // Leave paused fan control alone, but never keep following the previous profile.
            if (actual is byte mode && ProfileManager.IsSupportedMode(mode))
                await Task.Run(() => ReconcileFanModeAfterFailedSwitch(mode));
        }

        internal void ApplyPowerProfileForSource(PowerSourceKind source)
        {
            if (source == PowerSourceKind.Unknown || _suppressPowerProfile || _disposed)
                return;

            if (_isRestoringSession) _sourceDuringRestore = source;
            byte mode = ProfileManager.SourceProfileMode(ProfileIndexFor(source));
            // A later AC event can arrive while a battery switch is still waiting
            // behind the gate. Retire the waiting switch even when already on AC.
            _queuedSourceProfile = null;
            if (_pendingSelection?.Mode == mode) return;

            CancelPendingModeSwitch();
            _queuedSourceProfile = new(mode, source);
            _ = ApplyQueuedSourceProfileAsync(_queuedSourceProfile);
        }

        private async Task ApplyQueuedSourceProfileAsync(ModeSelection request)
        {
            if (!await TryEnterModeSwitchGateAsync()) return;
            try
            {
                if (!ReferenceEquals(request, _queuedSourceProfile)) return;
                _queuedSourceProfile = null;
                if (ActivePowerMode != request.Mode || _windowsPlanRetryMode == request.Mode)
                    await ApplyImmediateModeUnderGateAsync(request.Mode, applyCustomLimits: true);
                else
                    await CheckCurrentModePlanAsync(request.Mode);
            }
            finally { ExitModeSwitchGate(); }
        }

        private int ProfileIndexFor(PowerSourceKind source) => source switch
        {
            PowerSourceKind.Battery => ProfileManager.BatterySourceProfileIndexOrDefault(BatteryPowerModeIndex),
            _ => AcPowerModeIndex
        };

        private void RememberSourceProfile(byte mode, PowerSourceKind source)
        {
            if (_suppressPowerProfile || source is not (PowerSourceKind.Ac or PowerSourceKind.Battery))
                return;

            int index = ProfileManager.SourceProfileIndex(mode);
            _suppressPowerProfile = true;
            switch (source)
            {
                case PowerSourceKind.Battery:
                    if (BatteryPowerModeIndex != index)
                        BatteryPowerModeIndex = index;
                    break;
                default:
                    if (AcPowerModeIndex != index)
                        AcPowerModeIndex = index;
                    break;
            }
            _suppressPowerProfile = false;
        }

        partial void OnAcPowerModeIndexChanged(int value)
        {
            if (_suppressPowerProfile || value < 0)
                return;

            PersistSessionSettings();
            if (_currentPowerSource == PowerSourceKind.Ac)
                ApplyPowerProfileForSource(_currentPowerSource);
        }


        partial void OnBatteryPowerModeIndexChanged(int value)
        {
            if (_suppressPowerProfile)
                return;

            if (value < 0 || value >= ProfileManager.SourceProfileNames.Length)
            {
                _suppressPowerProfile = true;
                BatteryPowerModeIndex = ProfileManager.SourceProfileIndex(ProfileManager.DefaultBatterySourceMode);
                _suppressPowerProfile = false;
                PersistSessionSettings();
                if (_currentPowerSource == PowerSourceKind.Battery)
                    ApplyPowerProfileForSource(PowerSourceKind.Battery);
                return;
            }

            PersistSessionSettings();
            if (_currentPowerSource == PowerSourceKind.Battery)
                ApplyPowerProfileForSource(PowerSourceKind.Battery);
        }

        partial void OnIsBatteryEnergySaverEnabledChanged(bool value)
        {
            if (_suppressPowerProfile)
                return;

            PersistSessionSettings();
            _ = ApplyLatestEnergySaverChangeAsync(value, ++_energySaverRevision);
        }

        private async Task ApplyLatestEnergySaverChangeAsync(bool enabled, int revision)
        {
            if (!await TryEnterModeSwitchGateAsync()) return;
            try
            {
                if (revision != _energySaverRevision || enabled != IsBatteryEnergySaverEnabled) return;
                byte mode = ActivePowerMode;
                string? error = await Task.Run(() => ApplyEnergySaverToMode(mode, enabled));
                if (!_disposed && revision == _energySaverRevision && error != null)
                {
                    DiagnosticMessage = error;
                    if (_hw is Services.ProductionHardwareService)
                        Services.InfoWindowService.ShowWarning(GetModeTitle(mode), error);
                }
            }
            catch (Exception ex)
            {
                if (!_disposed && revision == _energySaverRevision) DiagnosticMessage = ex.Message;
            }
            finally { ExitModeSwitchGate(); }
        }

        private string? ApplyEnergySaverToMode(byte mode, bool enabled)
        {
            if (_disposed || _hw is not Services.ProductionHardwareService || PowerPlanTestExecutor != null)
                return null;
            if (!ModePowerPlans.TryResolve(mode, out var scheme, out string error)) return error;
            if (PowerLimitController.SetEnergySaverOnBattery(scheme, enabled)) return null;
            return Services.LocalizationService.Translate(
                "Battery Energy Saver could not be applied to the current Windows power plan.");
        }

        private void NotifyModeSelectionsChanged()
        {
            OnPropertyChanged(nameof(PendingPowerMode));
            OnPropertyChanged(nameof(IsEcoActive));
            OnPropertyChanged(nameof(IsQuietActive));
            OnPropertyChanged(nameof(IsBalancedActive));
            OnPropertyChanged(nameof(IsPerformActive));
            OnPropertyChanged(nameof(IsTurboActive));
            OnPropertyChanged(nameof(IsEcoOrQuietActive));
            OnPropertyChanged(nameof(EcoOrQuietModeName));
            OnPropertyChanged(nameof(EcoOrQuietModeParam));
        }

        private void UpdateModeName(byte mode)
        {
            PowerModeName = GetModeTitle(mode);
            ActiveModeWattageInfo = "N/A";
        }

        [RelayCommand]
        public async Task SetCpuBoostAsync(string boostModeStr)
        {
            if (!int.TryParse(boostModeStr, out int boostVal))
                return;
            byte mode = ActivePowerMode;
            int index = mode switch { 0x06 => 0, 0x00 => 1, 0x04 => 3, 0x05 => 4, _ => 2 };
            int boost = Math.Clamp(boostVal, 0, 6);
            SetCpuBoostForModeIndex(index, boost);
            try
            {
                TuningStore.Update(cfg =>
                {
                    var profile = mode switch
                    {
                        0 => cfg.Tuning.Quiet,
                        1 => cfg.Tuning.Balanced,
                        4 => cfg.Tuning.Performance,
                        5 => cfg.Tuning.Turbo,
                        6 => cfg.Tuning.Eco,
                        _ => cfg.Tuning.Balanced
                    };
                    profile.CpuBoostMode = boost;
                    profile.CpuBoost = boost > 0;
                    if (cfg.Tuning.CpuSchedules.TryGetValue(ModeName(mode), out var existing) && existing is not null)
                        existing.Ac = existing.Ac with { BoostMode = boost };
                });
            }
            catch { }
            if (!await TryEnterModeSwitchGateAsync()) return;
            try
            {
                if (!_disposed && ActivePowerMode == mode)
                    await ApplyCpuBoostForModeAsync(mode);
            }
            finally { ExitModeSwitchGate(); }
        }

        internal static string GetCpuBoostModeName(int boostMode) =>
            CpuBoostModeNames[Math.Clamp(boostMode, 0, CpuBoostModeNames.Length - 1)];

        partial void OnCpuBoostModeChanged(int value)
        {
            int boost = Math.Clamp(value, 0, 6);
            CpuBoostModeName = GetCpuBoostModeName(boost);

        }
    }
}

