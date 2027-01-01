using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Predex.WinUI.Services;
using PreySense.Core.Hardware;
using PreySense.Frontend.Services;
using Windows.Globalization.NumberFormatting;

namespace Predex.WinUI.Pages;

public sealed partial class TuningPage
{
    private byte? _presetMode;
    private bool _presetBusy;
    private bool _presetInputFocused;
    private bool _ratioStopShown;

    private const string RatioSummary = "On AC, cap Performance at 44× and Beast at 46×. Unplugging or quitting normally leaves a 42× cap. Power and voltage stay unchanged.";
    private const string ApplyRatio = "Apply 44× only";
    private const string StopRatio = "Stop ratio tuning";

    private void SectionsSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (IsLoaded && args.NewSize.Height != args.PreviousSize.Height)
            _dispatcher?.TryEnqueue(() => App.CurrentShell?.RefitCurrentPageHeight());
    }

    private void ConfigurePresetNumbers()
    {
        // Preserve the exact signed voltage step when a field is left untouched.
        foreach (var box in new[] { PresetPowerLong, PresetPowerShort, PresetRatio, PresetCore, PresetCache, PresetGpu })
        {
            box.NumberFormatter = new DecimalFormatter { IntegerDigits = 1, FractionDigits = 0, IsGrouped = false };
            // A NumberBox can hold uncommitted text until Enter or focus loss.
            // Never label that in-progress input as verified by the hardware.
            box.GotFocus += (_, _) => { _presetInputFocused = true; PresetInputChanged(); };
            box.LostFocus += (_, _) => { _presetInputFocused = false; PresetInputChanged(); };
            box.RegisterPropertyChangedCallback(NumberBox.TextProperty, (_, _) => PresetInputChanged());
        }
    }

    private void PresetInputChanged()
    {
        if (IsLoaded && !_presetBusy && _presetMode is 4 or 5)
            RefreshCpuPresetStatus(editorChanged: true);
    }

    private bool MatchesEditor(CpuTuningPreset p) =>
        ReadPresetNumber(PresetPowerLong) == p.Pl1Watts && ReadPresetNumber(PresetPowerShort) == p.Pl2Watts &&
        ReadPresetNumber(PresetRatio) == p.Ratio && ReadPresetNumber(PresetCore, true) == p.CoreMv &&
        ReadPresetNumber(PresetCache, true) == p.CacheMv && ReadPresetNumber(PresetGpu, true) == p.GpuMv;

    private void LoadCpuPreset()
    {
        var mode = _vm?.ActivePowerMode;
        if (mode != _presetMode)
        {
            _presetMode = mode;
            if (mode is 0x04 or 0x05)
                DisplayCpuPreset(CpuTuningService.Instance.ForMode(mode.Value));
        }
        RefreshCpuPresetStatus();
    }

    private void DisplayCpuPreset(CpuTuningPreset p)
    {
        PresetPowerLong.Value = p.Pl1Watts;
        PresetPowerShort.Value = p.Pl2Watts;
        PresetRatio.Value = p.Ratio;
        PresetCore.Value = p.CoreMv;
        PresetCache.Value = p.CacheMv;
        PresetGpu.Value = p.GpuMv;
    }

    private void OnCpuPresetStatusChanged() => _dispatcher?.TryEnqueue(() =>
    {
        if (IsLoaded) RefreshCpuPresetStatus();
    });

    private bool CanStartRatio(CpuTuningService service) =>
        _presetMode == 4 && service.CanOfferRatio && !service.RatioArmed && !service.HasXtuWork &&
        !service.NeedsRecovery && CpuPresetConflict.Visibility != Visibility.Visible;

    private void RefreshRatioActions()
    {
        var service = CpuTuningService.Instance;
        _ratioStopShown = service.RatioArmed;
        bool show = !service.NeedsRecovery && (_ratioStopShown || (_presetMode == 4 && service.CanOfferRatio));
        CpuRatioPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        CpuRatioDivider.Visibility = show && !_ratioStopShown ? Visibility.Visible : Visibility.Collapsed;
        bool start = show && CanStartRatio(service);
        CpuPresetApplyAll.Visibility = start && MatchesEditor(service.ForMode(4) with { Ratio = 44 })
            ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        CpuRatioHint.Text = Loc.T(!_ratioStopShown && service.HasXtuWork
            ? "Stop XTU tuning in all modes to use ratio tuning." : RatioSummary);
        CpuRatioButton.Content = Loc.T(_ratioStopShown ? StopRatio : ApplyRatio);
        AutomationProperties.SetHelpText(CpuRatioButton, CpuRatioHint.Text);
        CpuRatioButton.IsEnabled = !_presetBusy && (_ratioStopShown || start);
    }

    private void RefreshCpuPresetStatus(bool editorChanged = false)
    {
        var service = CpuTuningService.Instance;
        bool editing = false;
        CpuRecoveryRetry.Visibility = service.NeedsRecovery ? Visibility.Visible : Visibility.Collapsed;
        RefreshRatioActions();
        CpuPresetEditor.Visibility = !service.NeedsRecovery && !service.RatioArmed && _presetMode is 0x04 or 0x05
            ? Visibility.Visible : Visibility.Collapsed;
        if (service.NeedsRecovery)
            CpuPresetMode.Text = Loc.T("Automatic tuning paused. Check current values before restoring.");
        else if (service.RatioArmed)
            CpuPresetMode.Text = service.ActiveRatio is int limit
                ? LocalizationService.Format("Ratio tuning on · Last verified cap {0}×", limit)
                : Loc.T("Ratio tuning on · Awaiting hardware verification");
        else if (_presetMode is 0x04 or 0x05)
        {
            byte mode = _presetMode.Value;
            var saved = service.ForMode(mode);
            editing = _presetInputFocused || !MatchesEditor(saved);
            var modeName = Loc.T(_presetMode == 0x04 ? "Performance" : "Beast");
            var state = Loc.T(editing ? "Editing · Apply to use these values" :
                service.IsVerified(mode, saved) ? "Verified by Intel XTU" :
                service.IsEnabled(mode) ? "Enabled, awaiting verification" :
                service.CanStop(mode) ? "New preset not applied. Previous changes can still be restored." : "CPU tuning off");
            CpuPresetMode.Text = LocalizationService.Format("{0} mode · {1}", modeName, state);
            CpuPresetRestore.IsEnabled = service.CanStop(mode);
        }
        else
            CpuPresetMode.Text = Loc.T("Select Performance or Beast to edit CPU tuning.");

        if (editorChanged && _statusResults.ContainsKey(CpuPresetStatus)) return;
        var status = service.StatusFor(_presetMode, editing);
        if (editorChanged && CpuPresetStatus.Text == status) return;
        ClearStatus(CpuPresetStatus);
        CpuPresetStatus.Text = status;
        CpuPresetStatus.Visibility = string.IsNullOrWhiteSpace(status) ? Visibility.Collapsed : Visibility.Visible;
    }

    // ValidationMode.Disabled preserves invalid input. Read the visible text, never the
    // previous valid Value, so a cleared or malformed field cannot trigger a stale write.
    private static double ReadPresetNumber(NumberBox box, bool voltage = false)
    {
        if (string.IsNullOrWhiteSpace(box.Text)) return double.NaN;
        double value = ((DecimalFormatter)box.NumberFormatter).ParseDouble(box.Text) ?? double.NaN;
        if (!double.IsFinite(value) || value < box.Minimum || value > box.Maximum) return double.NaN;
        if (!voltage) return value == Math.Truncate(value) ? value : double.NaN;
        const double step = CpuTuningPreset.StepMv;
        return Math.Round(value / step) * step;
    }

    private bool ValidatePresetValue(NumberBox box, double value, bool voltage = false)
    {
        if (double.IsFinite(value)) return true;
        var range = voltage
            ? LocalizationService.Format("Enter a value from {0} to {1}.", box.Minimum, box.Maximum)
            : LocalizationService.Format("Enter a whole number from {0} to {1}.", box.Minimum, box.Maximum);
        ShowPresetError(box, AutomationProperties.GetName(box) + " · " + range);
        return false;
    }

    private void ShowPresetError(NumberBox box, string message)
    {
        SetStatus(message, false, CpuPresetStatus);
        _dispatcher?.TryEnqueue(() =>
        {
            if (!IsLoaded || VoltageSection.Visibility != Visibility.Visible) return;
            box.Focus(FocusState.Programmatic);
            RevealPresetStatus();
        });
    }

    private async void ReadCpuPreset_Click(object sender, RoutedEventArgs e)
    {
        if (_presetBusy) return;
        SetPresetWorking(true);
        try
        {
            await CheckExternalTunersAsync();
            await CpuTuningService.Instance.ReadAsync();
            if (IsLoaded) RefreshCpuPresetStatus();
        }
        catch (Exception ex)
        {
            SetStatus(Loc.T("Could not read the current tuning state: ") + ex.Message, false, CpuPresetStatus);
        }
        finally
        {
            SetPresetWorking(false);
            RevealPresetStatus();
        }
    }

    private void SetPresetWorking(bool busy)
    {
        _presetBusy = busy;
        CpuPresetRead.IsEnabled = CpuPresetEditor.IsEnabled = CpuRecoveryRetry.IsEnabled = !busy;
        CpuRatioButton.IsEnabled = !busy && (_ratioStopShown || CanStartRatio(CpuTuningService.Instance));
    }

    private async void RetryCpuRecovery_Click(object sender, RoutedEventArgs e)
    {
        var service = CpuTuningService.Instance;
        if (_presetBusy || !service.NeedsRecovery) return;
        SetPresetWorking(true);
        try
        {
            if (await ConfirmResetAsync(Loc.T("Retry CPU restore"),
                Loc.T("Restore only values changed by Performix. Keep changes made by other tools."),
                Loc.T("Stop and restore")) && IsLoaded && service.NeedsRecovery)
                await service.RetryRestoreAsync();
        }
        catch (Exception ex)
        {
            SetStatus(Loc.T("Restore failed: ") + ex.Message, false, CpuPresetStatus);
        }
        finally
        {
            SetPresetWorking(false);
            RevealPresetStatus();
        }
    }

    private void RevealPresetStatus()
    {
        _dispatcher?.TryEnqueue(() =>
        {
            if (IsLoaded && VoltageSection.Visibility == Visibility.Visible && CpuPresetStatus.Visibility == Visibility.Visible)
                CpuPresetStatus.StartBringIntoView();
        });
    }

    private async void ApplyCpuPreset_Click(object sender, RoutedEventArgs e) => await ChangeCpuPresetAsync(true);
    private async void DisableCpuPreset_Click(object sender, RoutedEventArgs e) => await ChangeCpuPresetAsync(false);
    private async void ApplyAllXtu_Click(object sender, RoutedEventArgs e) => await ChangeCpuPresetAsync(true, allXtu: true);

    private async void CpuRatio_Click(object sender, RoutedEventArgs e)
    {
        var service = CpuTuningService.Instance;
        var mode = _presetMode;
        bool stop = _ratioStopShown;
        if (_presetBusy || mode == null || mode != _vm?.ActivePowerMode || stop != service.RatioArmed ||
            service.NeedsRecovery || (!stop && !CanStartRatio(service))) return;
        SetPresetWorking(true);
        try
        {
            if (stop)
            {
                if (!await ConfirmResetAsync(Loc.T(StopRatio), Loc.T("On AC, restore the original ratio table. On battery, keep the 42× cap."),
                    Loc.T(StopRatio)) || _presetMode != mode || _vm?.ActivePowerMode != mode ||
                    !service.RatioArmed || service.NeedsRecovery) return;
                await service.StopRatioAsync();
            }
            else
            {
                var saved = service.ForMode(4);
                if (!MatchesEditor(saved) && !MatchesEditor(saved with { Ratio = 44 }))
                {
                    SetStatus(Loc.T("Save or revert your other edits first."), false, CpuPresetStatus);
                    return;
                }
                if (await CheckExternalTunersAsync() || !IsLoaded || _vm?.ActivePowerMode != mode ||
                    !CanStartRatio(service)) return;
                await ConfirmRatioAsync(service, saved);
            }
            if (IsLoaded) RefreshCpuPresetStatus();
        }
        catch (Exception ex)
        {
            SetStatus(Loc.T(stop ? "Restore failed: " : "Apply failed: ") + ex.Message, false, CpuPresetStatus);
        }
        finally
        {
            SetPresetWorking(false);
            RevealPresetStatus();
        }
    }

    private async Task ConfirmRatioAsync(CpuTuningService service, CpuTuningPreset saved)
    {
        var dialog = new ContentDialog
        {
            Title = Loc.T("Performance") + " · 44×",
            Content = Loc.T(RatioSummary) + "\n\n" + Loc.T("Save 44× for Performance. Other AC modes use the original table. Enable again after restarting Performix."),
            PrimaryButtonText = Loc.T(ApplyRatio),
            SecondaryButtonText = Loc.T("Save only"),
            CloseButtonText = Loc.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
        };
        var choice = await dialog.ShowAsync();
        if (choice == ContentDialogResult.None || !IsLoaded || _vm?.ActivePowerMode != 4 ||
            !CanStartRatio(service) || service.ForMode(4) != saved) return;
        if (choice == ContentDialogResult.Primary)
            await service.EnableRatioAsync();
        else
            await service.SaveOnlyAsync(4, saved with { Ratio = 44 });
        // Keep an unsaved 44× draft if the service rejected the request before saving.
        if (IsLoaded && _presetMode == 4 && service.ForMode(4).Ratio == 44)
            PresetRatio.Value = 44;
    }

    private async Task ChangeCpuPresetAsync(bool apply, bool allXtu = false)
    {
        if (_presetBusy || _presetMode is not (0x04 or 0x05) || _vm?.ActivePowerMode != _presetMode) return;
        byte mode = _presetMode.Value;
        SetPresetWorking(true);
        try
        {
            var service = CpuTuningService.Instance;
            if (service.RatioArmed || service.NeedsRecovery) return;
            if (apply)
            {
                double pl1 = ReadPresetNumber(PresetPowerLong), pl2 = ReadPresetNumber(PresetPowerShort);
                double ratio = ReadPresetNumber(PresetRatio);
                double core = ReadPresetNumber(PresetCore, true), cache = ReadPresetNumber(PresetCache, true);
                double gpu = ReadPresetNumber(PresetGpu, true);
                if (!ValidatePresetValue(PresetPowerLong, pl1) || !ValidatePresetValue(PresetPowerShort, pl2)
                    || !ValidatePresetValue(PresetRatio, ratio) || !ValidatePresetValue(PresetCore, core, true)
                    || !ValidatePresetValue(PresetCache, cache, true) || !ValidatePresetValue(PresetGpu, gpu, true))
                    return;
                if (pl1 > pl2)
                {
                    ShowPresetError(PresetPowerShort, Loc.T("The short power limit (PL2) must be at least PL1."));
                    return;
                }
                var preset = new CpuTuningPreset((int)pl1, (int)pl2, (int)ratio, core, cache, gpu);
                // An action shown as "Save only" must stay write-free even if the
                // other process has just closed. Refresh the label for the next click.
                bool wasSaveOnly = CpuPresetConflict.Visibility == Visibility.Visible;
                bool saveOnly = await CheckExternalTunersAsync() || wasSaveOnly;
                if (!IsLoaded || _presetMode != mode || _vm?.ActivePowerMode != mode ||
                    service.RatioArmed || service.NeedsRecovery) return;
                var saved = service.ForMode(mode);
                if (!saveOnly && !allXtu && CanStartRatio(service) && preset == (saved with { Ratio = 44 }))
                {
                    await ConfirmRatioAsync(service, saved);
                    if (IsLoaded) RefreshCpuPresetStatus();
                    RevealPresetStatus();
                    return;
                }
                var dialog = new ContentDialog
                {
                    Title = Loc.T(saveOnly ? "Save only" : "Apply all settings via XTU") + " · " + Loc.T(mode == 0x04 ? "Performance" : "Beast"),
                    Content = $"PL1 {pl1} W  ·  PL2 {pl2} W  ·  {ratio}×\n"
                        + LocalizationService.Format("Core / Cache / Intel GPU (mV) · {0} / {1} / {2}", core, cache, gpu)
                        + "\n\n" + Loc.T(saveOnly ? "Save the preset for this mode without changing current CPU settings."
                            : "Performix will write and verify these settings. This mode will use them on AC power. Undervolting can cause crashes."),
                    PrimaryButtonText = Loc.T(saveOnly ? "Save only" : "Apply"),
                    SecondaryButtonText = saveOnly ? "" : Loc.T("Save only"),
                    CloseButtonText = Loc.T("Cancel"),
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = XamlRoot,
                    RequestedTheme = ActualTheme,
                };
                var choice = await dialog.ShowAsync();
                if (choice == ContentDialogResult.None || service.RatioArmed || service.NeedsRecovery ||
                    !IsLoaded || _presetMode != mode || _vm?.ActivePowerMode != mode) return;
                DisplayCpuPreset(preset);
                if (saveOnly || choice == ContentDialogResult.Secondary) await service.SaveOnlyAsync(mode, preset);
                else await service.ApplyAsync(mode, preset);
            }
            else
            {
                if (!await ConfirmResetAsync(Loc.T("Stop CPU tuning for this mode?"),
                    Loc.T("If this mode is active, the original CPU settings will be restored. Saved values stay available."),
                    Loc.T("Stop and restore")) || _presetMode != mode || _vm?.ActivePowerMode != mode ||
                    service.RatioArmed || service.NeedsRecovery) return;
                await service.DisableAsync(mode);
                if (_presetMode == mode) DisplayCpuPreset(service.ForMode(mode));
            }
            RefreshCpuPresetStatus();
            RevealPresetStatus();
        }
        catch (Exception ex)
        {
            SetStatus(Loc.T(apply ? "Apply failed: " : "Restore failed: ") + ex.Message, false, CpuPresetStatus);
            RevealPresetStatus();
        }
        finally
        {
            SetPresetWorking(false);
        }
    }
}
