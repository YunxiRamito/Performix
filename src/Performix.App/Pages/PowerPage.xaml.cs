using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Predex.WinUI.Services;
using PreySense.Frontend.Services;
using PreySense.Frontend.ViewModels;
using PreySense.Mode;
using System.ComponentModel;

namespace Predex.WinUI.Pages;

public sealed record PowerPlanRow(string Mode, string Plan)
{
    public string Description => $"{Mode} → {Plan}";
}

public sealed partial class PowerPage : Page, INotifyPropertyChanged, IPredexPage
{
    private readonly DispatcherQueue _queue;
    private readonly PropertyChangedSubscription _subscription = new();
    private MainViewModel? _vm;
    private bool _syncing;
    private bool _changingLimit;

    public PowerPage()
    {
        InitializeComponent();
        _queue = DispatcherQueue;
        Loaded += OnLoaded;
        Unloaded += (_, _) => _subscription.Detach();
        Loc.TrackPage(this, OnLanguageChanged);
    }

    public MainViewModel? Vm
    {
        get => _vm;
        set
        {
            if (ReferenceEquals(value, _vm)) return;
            _subscription.Detach();
            _vm = value;
            if (value is null)
            {
                Bindings.StopTracking();
                return;
            }

            PropertyChanged?.Invoke(this, new(nameof(Vm)));
            if (IsLoaded) _subscription.Attach(value, OnVmPropertyChanged);
            // The tray can open this page before the first XAML layout pass.
            // Populate the switches, text and visibility before the shell measures it.
            Bindings.Update();
            SyncSelections(rebuild: true);
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _subscription.Attach(Vm, OnVmPropertyChanged);
        SyncSelections();
    }

    private void OnLanguageChanged(object? sender, EventArgs args)
    {
        Bindings.Update();
        SyncSelections(rebuild: true);
        Refit();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        var name = args.PropertyName;
        if (name is not (nameof(MainViewModel.AcPowerModeIndex) or
                         nameof(MainViewModel.BatteryPowerModeIndex) or
                         nameof(MainViewModel.SourceProfileNames) or
                         nameof(MainViewModel.UsbChargingCutoffPercent) or
                         nameof(MainViewModel.UsbChargingStatus))) return;

        void Refresh()
        {
            if (!IsLoaded || Vm != sender) return;
            if (name == nameof(MainViewModel.UsbChargingStatus)) Refit();
            else SyncSelections(rebuild: name == nameof(MainViewModel.SourceProfileNames));
        }

        if (_queue.HasThreadAccess) Refresh();
        else _queue.TryEnqueue(Refresh);
    }

    // Populate before assigning the index. An empty ComboBox can otherwise push -1
    // back into a two-way binding when the shell creates or reuses the page.
    private void SyncSelections(bool rebuild = false)
    {
        if (Vm is not { } vm || _syncing) return;
        _syncing = true;
        try
        {
            if (rebuild)
            {
                var profiles = vm.SourceProfileNames.Select(ModeLabel).ToArray();
                CmbAcPowerMode.ItemsSource = profiles;
                CmbBatteryPowerMode.ItemsSource = profiles;
                PlanRows.ItemsSource = profiles.Select((name, index) =>
                    new PowerPlanRow(name, PlanName(ProfileManager.SourceProfileMode(index))))
                    .ToArray();
            }
            SelectMode(CmbAcPowerMode, vm.AcPowerModeIndex);
            SelectMode(CmbBatteryPowerMode, vm.BatteryPowerModeIndex);
            CmbUsbCharging.SelectedIndex = vm.UsbChargingCutoffPercent switch
            {
                0 => 0, 10 => 1, 20 => 2, 30 => 3, _ => -1
            };
        }
        finally { _syncing = false; }
    }

    private static void SelectMode(ComboBox combo, int index)
    {
        bool available = index >= 0 && index < combo.Items.Count;
        combo.IsEnabled = available;
        combo.SelectedIndex = available ? index : -1;
    }

    // Core retains "Turbo" as the legacy profile key. The home and tuning
    // pages call this mode Beast in every language, including English.
    private static string ModeLabel(string key) => Loc.T(key == "Turbo" ? "Beast" : key);

    private static string PlanName(byte mode)
    {
        // The Windows plan and the Performix profile have different names in
        // several languages. English calls both "Balanced".
        string key = ModePowerPlans.LabelKey(mode);
        return key == "Windows balanced" && LocalizationService.CurrentLanguage == "en-US"
            ? "Balanced" : Loc.T(key);
    }

    // This is the configured target. A failed switch remains visible below the
    // expander even when the user has collapsed the five-mode list.
    public string PlanSummary(byte mode) => ProfileManager.IsSupportedMode(mode)
        ? LocalizationService.Format("Target · {0} → {1}",
            ModeLabel(ProfileManager.ModeToProfileName(mode)), PlanName(mode))
        : Loc.T("Current mode unavailable.");

    private void PowerPlans_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (IsLoaded && args.PreviousSize.Height > 0 && args.PreviousSize.Height != args.NewSize.Height)
            Refit();
    }

    private void PowerMode_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_syncing || !IsLoaded || Vm is not { } vm || sender is not ComboBox combo ||
            combo.SelectedIndex < 0 || combo.SelectedIndex >= vm.SourceProfileNames.Count) return;

        if (combo == CmbAcPowerMode) vm.AcPowerModeIndex = combo.SelectedIndex;
        else if (combo == CmbBatteryPowerMode) vm.BatteryPowerModeIndex = combo.SelectedIndex;
    }

    private async void UsbCharging_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_syncing || !IsLoaded || Vm is not { } vm || !vm.CanChangeUsbCharging ||
            CmbUsbCharging.SelectedItem is not ComboBoxItem { Tag: string tag } ||
            !int.TryParse(tag, out int percent) || percent == vm.UsbChargingCutoffPercent) return;

        // SetUsbChargingAsync publishes its failure status and the last confirmed cutoff.
        await vm.SetUsbChargingAsync(percent);
        if (IsLoaded && Vm == vm) SyncSelections();
    }

    // Initial device discovery reads only the enabled flag. The hardware exposes
    // two charge caps, so the bar and its label must both use that same flag.
    public double CapValue(bool enabled) => enabled ? 80 : 100;

    public string CapText(bool enabled) => enabled
        ? Loc.T("Charging stops at 80% to reduce battery wear.")
        : Loc.T("The battery can charge to 100%.");

    public Visibility StatusVisibility(string? status) =>
        string.IsNullOrWhiteSpace(status) ? Visibility.Collapsed : Visibility.Visible;

    private async void BatteryLimit_Toggled(object sender, RoutedEventArgs args)
    {
        if (_changingLimit || !IsLoaded || Vm is not { } vm || sender is not ToggleSwitch toggle ||
            vm.IsBatteryLimitEnabled == toggle.IsOn) return;

        bool target = toggle.IsOn;
        _changingLimit = true;
        toggle.IsEnabled = false;
        BatteryFeedback.IsOpen = false;
        try
        {
            await vm.ToggleBatteryLimitCommand.ExecuteAsync(null);
        }
        catch (Exception ex) { ShellLog.Write("power", $"Charge limit change failed: {ex.Message}"); }
        finally
        {
            if (Vm == vm)
            {
                toggle.IsOn = vm.IsBatteryLimitEnabled;
                if (target != vm.IsBatteryLimitEnabled)
                {
                    BatteryFeedback.Visibility = Visibility.Visible;
                    BatteryFeedback.IsOpen = true;
                    Refit();
                }
            }
            toggle.IsEnabled = true;
            _changingLimit = false;
        }
    }

    private void BatteryFeedback_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (sender.IsOpen) return;
        sender.Visibility = Visibility.Collapsed;
        Refit();
    }

    private void Refit() => _queue.TryEnqueue(() =>
    {
        if (IsLoaded) App.CurrentShell?.RefitCurrentPageHeight();
    });
}
