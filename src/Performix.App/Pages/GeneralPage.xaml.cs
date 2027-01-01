using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Predex.WinUI.Services;
using PreySense.Core.Configuration;
using PreySense.Frontend.Services;
using PreySense.Frontend.ViewModels;
using System.ComponentModel;
using WindowBehaviorSettings = Predex.WinUI.Services.WindowBehaviorSettings;
using WindowBehaviorStore = Predex.WinUI.Services.WindowBehaviorStore;

namespace Predex.WinUI.Pages;

public sealed partial class GeneralPage : Page, INotifyPropertyChanged, IPredexPage
{
    private bool _syncing;
    private MainViewModel? _vm;
    private string? _feedbackKey;

    public GeneralPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Loc.TrackPage(this, OnLanguageChanged);
    }

    public MainViewModel? Vm
    {
        get => _vm;
        set
        {
            if (ReferenceEquals(_vm, value)) return;
            _vm = value;
            if (value is null) Bindings.StopTracking();
            else PropertyChanged?.Invoke(this, new(nameof(Vm)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string RunOnStartupHint => Loc.T(StartupTaskService.IsAvailable
        ? "Start in the system tray when you sign in."
        : "This test build leaves the installed app's startup task unchanged.");

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        _syncing = true;
        try
        {
            BuildLanguageItems();
            var snapshot = ConfigurationService.Instance.GetSnapshot();
            var settings = WindowBehaviorStore.Read(snapshot);
            ChkAlwaysOnTop.IsOn = settings.AlwaysOnTop;
            ChkSpecialKeyWake.IsOn = settings.SpecialKeyWake;
            ChkMcpBridge.IsOn = App.IsMcpServerRunning;
            if (snapshot.General.McpBridgeEnabled != ChkMcpBridge.IsOn)
                Report("Local AI control differs from the saved setting. The switch shows its current state.");
        }
        catch (Exception ex)
        {
            Report("Could not read the window settings. Reopen this page to retry.", ex);
        }
        finally { _syncing = false; }

        if (Vm is { } vm)
        {
            try { await vm.RefreshStartupPreferenceAsync(); }
            catch (Exception ex) { Report("Could not verify startup settings.", ex); }
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs args)
    {
        _syncing = true;
        try
        {
            // Native language names never change. Avoid rebuilding the open popup
            // from inside its own SelectionChanged callback.
            foreach (var item in CmbLanguage.Items.OfType<ComboBoxItem>())
                if (!item.IsEnabled) ToolTipService.SetToolTip(item, Loc.T("This translation is not available yet."));
            CmbLanguage.SelectedIndex = LocalizationService.LanguageIndex;
            if (_feedbackKey != null) GeneralFeedback.Message = Loc.T(_feedbackKey);
            Bindings.Update();
            Refit();
        }
        finally { _syncing = false; }
    }

    // Show native language names. Translation availability and order come from the service.
    private void BuildLanguageItems()
    {
        CmbLanguage.Items.Clear();
        foreach (var language in LocalizationService.LanguageOptions)
        {
            var item = new ComboBoxItem
            {
                Content = language.NativeName,
                Tag = language.Tag,
                IsEnabled = language.HasTranslation
            };
            if (!language.HasTranslation)
                ToolTipService.SetToolTip(item, Loc.T("This translation is not available yet."));
            CmbLanguage.Items.Add(item);
        }
        CmbLanguage.SelectedIndex = LocalizationService.LanguageIndex;
    }

    private void Language_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_syncing || !IsLoaded || CmbLanguage.SelectedItem is not ComboBoxItem { Tag: string tag } ||
            LocalizationService.FindLanguage(tag) is not { HasTranslation: true } ||
            tag == LocalizationService.CurrentLanguage) return;

        ClearFeedback();
        LocalizationService.SetLanguage(tag);
        Vm?.RefreshLocalizedText();
        try { ConfigurationService.Instance.Update(c => c.General.Language = tag); }
        catch (Exception ex) { Report("Language changed for this session only. Could not save the choice.", ex); }
    }

    // This command reads its own ViewModel property as the requested value. OneWay
    // binding keeps a readback or an initial load from toggling the scheduled task.
    private async void RunOnStartup_Toggled(object sender, RoutedEventArgs args)
    {
        if (_syncing || !IsLoaded || sender is not ToggleSwitch toggle || Vm is not { } vm ||
            !vm.CanChangeRunOnStartup || toggle.IsOn == vm.IsRunOnStartupEnabled) return;

        ClearFeedback();
        bool target = toggle.IsOn;
        try
        {
            vm.IsRunOnStartupEnabled = target;
            await vm.ToggleRunOnStartupCommand.ExecuteAsync(null);
            // The Windows task and the saved preference can fail independently.
            // Read both instead of inferring success from a shared diagnostic string.
            await vm.RefreshStartupPreferenceAsync();
            if (vm.IsRunOnStartupEnabled != target)
                Report("Windows could not change the startup task. Check your permissions.");
            else if (StartupPreferenceStore.Read() != target)
                Report("Windows changed the startup task, but Performix could not save your choice.");
        }
        catch (Exception ex)
        {
            vm.IsRunOnStartupEnabled = !target;
            Report("Could not verify startup settings.", ex);
        }
        finally
        {
            if (Vm == vm && IsLoaded) Bindings.Update();
        }
    }

    private void AlwaysOnTop_Toggled(object sender, RoutedEventArgs args) =>
        UpdateWindowSetting(ChkAlwaysOnTop, (shell, enabled) => shell.ApplyAlwaysOnTop(enabled),
            (settings, enabled) => settings.AlwaysOnTop = enabled);

    private void SpecialKeyWake_Toggled(object sender, RoutedEventArgs args) =>
        UpdateWindowSetting(ChkSpecialKeyWake, (shell, enabled) => shell.SetSpecialKeyWake(enabled),
            (settings, enabled) => settings.SpecialKeyWake = enabled);

    private void UpdateWindowSetting(ToggleSwitch toggle, Action<Shell.ShellWindow, bool> apply,
        Action<WindowBehaviorSettings, bool> edit)
    {
        if (_syncing || !IsLoaded || App.CurrentShell is not { } shell) return;
        ClearFeedback();
        bool next = toggle.IsOn;
        _syncing = true;
        try
        {
            apply(shell, next);
            var store = ConfigurationService.Instance;
            var settings = WindowBehaviorStore.Read(store.GetSnapshot());
            edit(settings, next);
            WindowBehaviorStore.Write(store, settings);
        }
        catch (Exception ex)
        {
            try
            {
                apply(shell, !next);
                toggle.IsOn = !next;
                Report("Could not save the setting. The previous value was restored.", ex);
            }
            catch (Exception restoreError)
            {
                Report("Could not confirm the change. Reopen the panel to check.", restoreError);
            }
        }
        finally { _syncing = false; }
    }

    private void McpBridge_Toggled(object sender, RoutedEventArgs args)
    {
        if (_syncing || !IsLoaded || sender is not ToggleSwitch toggle) return;
        ClearFeedback();
        _syncing = true;
        bool target = toggle.IsOn;
        try
        {
            App.SetMcpBridgeEnabled(target);
            if (App.IsMcpServerRunning != target)
            {
                Report("Could not change local AI control. Check the connection and try again.");
                return;
            }
            ConfigurationService.Instance.Update(c => c.General.McpBridgeEnabled = target);
        }
        catch (Exception ex)
        {
            // Never re-enable local access after the user explicitly turned it off.
            // If enabling failed to persist, return to the original disabled state.
            if (target) App.SetMcpBridgeEnabled(false);
            Report(App.IsMcpServerRunning == target
                ? "Local AI control changed for this session only. Check it again after restart."
                : "Could not change local AI control. Check the connection and try again.", ex);
        }
        finally
        {
            toggle.IsOn = App.IsMcpServerRunning;
            _syncing = false;
        }
    }

    private void Report(string key, Exception? error = null)
    {
        ShellLog.Write("general", $"{key} {error?.Message}");
        _feedbackKey = key;
        GeneralFeedback.Message = Loc.T(key);
        GeneralFeedback.Visibility = Visibility.Visible;
        GeneralFeedback.IsOpen = true;
        Refit();
        DispatcherQueue.TryEnqueue(() =>
        {
            if (IsLoaded && GeneralFeedback.IsOpen) GeneralFeedback.StartBringIntoView();
        });
    }

    private void ClearFeedback()
    {
        if (GeneralFeedback.IsOpen) GeneralFeedback.IsOpen = false;
    }

    private void Feedback_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (sender.IsOpen) return;
        _feedbackKey = null;
        sender.Visibility = Visibility.Collapsed;
        Refit();
    }

    private void Refit() => DispatcherQueue.TryEnqueue(() =>
    {
        if (IsLoaded) App.CurrentShell?.RefitCurrentPageHeight();
    });
}
