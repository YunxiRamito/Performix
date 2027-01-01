using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Predex.WinUI.Services;
using PreySense.Frontend.Services;
using Windows.System;

namespace Predex.WinUI.Pages;

public sealed partial class SettingsPage : Page
{
    private SettingsCatalog _catalog = null!;
    private SettingsRow[] _results = [];
    private string _servicesLabel = "";

    public SettingsPage()
    {
        InitializeComponent();
        BuildDirectory();
        Loc.TrackPage(this, (_, _) =>
        {
            Bindings.Update();
            BuildDirectory();
            DispatcherQueue.TryEnqueue(() => App.CurrentShell?.RefitCurrentPageHeight());
        });
        PanelTransitions.Attach(DirectoryPanel, SearchPanel, NoResults, RelatedPanel);
    }

    private void BuildDirectory()
    {
        _servicesLabel = ServicesTitle.For(OemBrandProbe.Detect());
        _catalog = new SettingsCatalog(Loc.T, _servicesLabel);
        HardwareRows.ItemsSource = new[] { "Power", "Tuning", "Services" }.Select(DirectoryRow).ToArray();
        AppRows.ItemsSource = new[] { "General", "Personalize", "Update", "About" }.Select(DirectoryRow).ToArray();
        UpdateResults();
    }

    private SettingsRow DirectoryRow(string page) => CreateRow(_catalog.Page(page));

    private SettingsRow CreateRow(SettingsLink link)
    {
        var (icon, hint) = link.Page switch
        {
            "Power" => ("\uEBAA", Loc.T("Power modes, charging limit and USB")),
            "Tuning" => ("\uE9F5", Loc.T("CPU scheduling, undervolting and GPU clocks")),
            "Services" => ("\uE90F", Loc.T("Background services and their status")),
            "General" => ("\uE713", Loc.T("Language, startup, shortcuts and MCP")),
            "Personalize" => ("\uE790", Loc.T("Theme, accent colour and home panel")),
            "Update" => ("\uE895", Loc.T("Check for updates and manage downloads")),
            "About" => ("\uE946", LocalizationService.Format("Version {0}", UpdateCheckService.DisplayVersion)),
            "Fans" => ("\uE9D9", Loc.T("Fan speed")),
            "Lighting" => ("\uE9A9", "RGB"),
            "Overlay" => ("\uE7C4", Loc.T("FPS counter")),
            _ => ("\uE713", Loc.T("Settings"))
        };
        string title = link.Page == "Services" ? _servicesLabel : Loc.T(link.TitleKey);
        string description = link.Target == null ? hint : Loc.T(_catalog.Page(link.Page).TitleKey);
        return new SettingsRow(link, title, description, icon);
    }

    internal bool IsSearching => !string.IsNullOrWhiteSpace(SearchBox.Text);

    internal bool TryClearSearch()
    {
        if (SearchBox.Text.Length == 0) return false;
        SearchBox.Text = "";
        SearchBox.Focus(FocusState.Programmatic);
        return true;
    }

    internal void ResumeSearch()
    {
        if (!IsSearching) return;
        SearchBox.Focus(FocusState.Programmatic);
        SearchBox.SelectAll();
    }

    private void FocusSearch_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        SearchBox.Focus(FocusState.Keyboard);
        SearchBox.SelectAll();
        args.Handled = true;
    }

    private void Clear_Click(object sender, RoutedEventArgs e) => TryClearSearch();

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs args)
    {
        if (_catalog is not null) UpdateResults();
    }

    private void UpdateResults()
    {
        bool searching = IsSearching;
        _results = searching ? _catalog.Search(SearchBox.Text).Select(CreateRow).ToArray() : [];
        ResultsList.ItemsSource = _results;
        var related = _results.Length == 1
            ? SettingsCatalog.All.Where(link => link.Page == _results[0].Link.Page &&
                link.Target is not null && link != _results[0].Link).Take(5).Select(CreateRow).ToArray()
            : Array.Empty<SettingsRow>();
        RelatedList.ItemsSource = related;
        RelatedPanel.Visibility = related.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        DirectoryPanel.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
        SearchPanel.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        NoResults.Visibility = _results.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ResultHeading.Visibility = _results.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ResultHeading.Text = $"{Loc.T("Search results")}  ({_results.Length})";
        PageScroller.ChangeView(null, 0, null, true);
    }

    private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (_results.Length == 0 || args.Handled) return;
        if (args.Key == VirtualKey.Enter)
        {
            args.Handled = true;
            App.CurrentShell?.OpenSetting(_results[0].Link);
        }
        else if (args.Key == VirtualKey.Down &&
                 FocusManager.FindFirstFocusableElement(ResultsList) is Control first)
        {
            args.Handled = first.Focus(FocusState.Keyboard);
        }
    }

    private void Row_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SettingsRow row }) App.CurrentShell?.OpenSetting(row.Link);
    }

    private void Shortcut_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag }) App.CurrentShell?.NavigateTo(tag);
    }
}

// Public for the compiled WinUI DataTemplate. Only the page creates rows.
public sealed class SettingsRow
{
    internal SettingsRow(SettingsLink link, string title, string description, string icon)
        => (Link, Title, Description, Icon) = (link, title, description, icon);

    internal SettingsLink Link { get; }
    public string Id => Link.Target == null ? "BtnSettings" + Link.Page : "BtnSearch" + Link.Target;
    public string Title { get; }
    public string Description { get; }
    public string Icon { get; }
    public string VersionId => Link.Page == "About" ? "TxtSettingsVersion" : "";
}
