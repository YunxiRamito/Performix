using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Predex.WinUI.Pages;

public sealed partial class TuningPage
{
    // Keep editors and the read-only sampling session alive between sections.
    internal void OpenSection(string id)
    {
        var tab = id switch
        {
            "voltage" => TabVoltage,
            "gpu" => TabGpu,
            "diagnostics" => TabDiagnostics,
            "advanced" => TabAdvanced,
            _ => TabCpu
        };

        if (TuningSections.SelectedItem == tab)
            PageScroller.ChangeView(null, 0, null, true);
        else
            TuningSections.SelectedItem = tab;
    }

    private void TuningSection_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        // Selection can be raised while InitializeComponent is building the header.
        if (AdvancedSection is null || sender.SelectedItem is not { } tab) return;

        CpuSection.Visibility = tab == TabCpu ? Visibility.Visible : Visibility.Collapsed;
        VoltageSection.Visibility = tab == TabVoltage ? Visibility.Visible : Visibility.Collapsed;
        GpuSection.Visibility = tab == TabGpu ? Visibility.Visible : Visibility.Collapsed;
        DiagnosticsSection.Visibility = tab == TabDiagnostics ? Visibility.Visible : Visibility.Collapsed;
        AdvancedSection.Visibility = tab == TabAdvanced ? Visibility.Visible : Visibility.Collapsed;
        UpdateConflictBanner();
        PageScroller.ChangeView(null, 0, null, true);
        if (IsLoaded) _dispatcher?.TryEnqueue(() => App.CurrentShell?.RefitCurrentPageHeight());
    }

    private void UpdateConflictBanner()
    {
        bool cpu = TuningSections.SelectedItem == TabCpu;
        ExternalTunerInfoBar.Visibility = cpu && ExternalTunerInfoBar.IsOpen
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ConfigureSectionTransitions() =>
        PanelTransitions.Attach(CpuSection, VoltageSection, GpuSection, DiagnosticsSection, AdvancedSection,
            CpuPresetEditor, CpuRecoveryRetry, CpuPresetStatus, CpuPresetConflict, CpuPresetSafety,
            CpuRatioPanel, CpuPresetApplyAll);

    private async Task<bool> ConfirmResetAsync(string title, string description, string action)
    {
        if (!IsLoaded || XamlRoot is null) return false;
        var dialog = new ContentDialog
        {
            Title = title,
            Content = description,
            PrimaryButtonText = action,
            CloseButtonText = Loc.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary && IsLoaded;
    }
}
