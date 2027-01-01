// AppearanceService owns persisted preferences. A colour drag is previewed live,
// then written once when the flyout closes.
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Predex.WinUI.Services;
using PreySense.Frontend.Services;
using System;
using Windows.UI;

namespace Predex.WinUI.Pages
{
    public sealed partial class PersonalizePage : Page
    {
        private bool _syncing;
        private bool _accentPending;

        public PersonalizePage()
        {
            InitializeComponent();
            CreatePresetSwatches();
            Loaded += OnLoaded;
            Loc.TrackPage(this, OnLanguageChanged);
        }

        // ── Selection state read by the x:Bind function bindings ─────────────────
        public bool IsDarkSelected => AppearanceService.Theme == AppearanceTheme.Dark;
        public bool IsLightSelected => AppearanceService.Theme == AppearanceTheme.Light;
        public bool IsSystemThemeSelected => AppearanceService.Theme == AppearanceTheme.System;
        public bool IsWin11StyleSelected => AppearanceService.WindowStyle == WindowStyleKind.Windows11;
        public bool IsWin10StyleSelected => AppearanceService.WindowStyle == WindowStyleKind.Windows10;

        public double SelectionOpacity(bool selected) => selected ? 1 : 0;

        public string SelectionText(bool selected) => selected ? Loc.T("Selected") : string.Empty;

        public Style? StyleFor(bool selected, string selectedKey, string idleKey)
            => Resources.TryGetValue(selected ? selectedKey : idleKey, out object? value) && value is Style style
                ? style
                : null;

        // ── Lifetime ─────────────────────────────────────────────────────────────
        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            SyncFromState();
        }

        private void OnLanguageChanged(object? sender, EventArgs e)
        {
            SyncFromState();
        }

        // ── Interface: the four panel-row switches ───────────────────────────────
        private void UiStatusBar_Toggled(object sender, RoutedEventArgs e)
        {
            ApplyPanelSwitch(UiPanel.StatusBar, sender);
            UpdateStatusFieldAvailability();
        }

        private void UiGpuBar_Toggled(object sender, RoutedEventArgs e)
            => ApplyPanelSwitch(UiPanel.GpuBar, sender);

        private void UiRefreshRateBar_Toggled(object sender, RoutedEventArgs e)
            => ApplyPanelSwitch(UiPanel.RefreshRateBar, sender);

        private void UiWidgetBar_Toggled(object sender, RoutedEventArgs e)
            => ApplyPanelSwitch(UiPanel.WidgetBar, sender);

        /// <summary>
        /// The four fields of the status bar. Same write path as the row switches (SetUiPanel →
        /// appearance.json → UiPanelsChanged → HomePage re-renders the line), which is why they
        /// need no store of their own. The enum name travels in Tag so the four CheckBoxes can
        /// share one handler.
        /// </summary>
        private void StatusField_Changed(object sender, RoutedEventArgs e)
        {
            if (_syncing) return;
            if (sender is not CheckBox box || box.Tag is not string tag) return;
            if (!Enum.TryParse(tag, ignoreCase: true, out UiPanel field)) return;

            bool on = box.IsChecked == true;
            if (on == AppearanceService.IsUiPanelVisible(field)) return;
            AppearanceService.SetUiPanel(field, on);
            UpdateStatusFieldAvailability();
        }

        /// <summary>
        /// One write path for all four switches. A Toggled raised by SyncUiPanels is an echo,
        /// not a click, so it is compared with the stored flag first (same rule as the General
        /// page's switches). HomePage re-reads the flag through UiPanelsChanged.
        /// </summary>
        private void ApplyPanelSwitch(UiPanel panel, object sender)
        {
            if (_syncing) return;
            if (sender is not ToggleSwitch toggle) return;
            if (toggle.IsOn == AppearanceService.IsUiPanelVisible(panel)) return;

            AppearanceService.SetUiPanel(panel, toggle.IsOn);
        }

        private void SyncUiPanels()
        {
            _syncing = true;
            try
            {
                ChkUiStatusBar.IsOn = AppearanceService.IsUiPanelVisible(UiPanel.StatusBar);
                ChkUiGpuBar.IsOn = AppearanceService.IsUiPanelVisible(UiPanel.GpuBar);
                ChkUiRefreshRateBar.IsOn = AppearanceService.IsUiPanelVisible(UiPanel.RefreshRateBar);
                ChkUiWidgetBar.IsOn = AppearanceService.IsUiPanelVisible(UiPanel.WidgetBar);

                ChkStatusTemperature.IsChecked = AppearanceService.IsUiPanelVisible(UiPanel.StatusBarTemperature);
                ChkStatusUsage.IsChecked = AppearanceService.IsUiPanelVisible(UiPanel.StatusBarUsage);
                ChkStatusFrequency.IsChecked = AppearanceService.IsUiPanelVisible(UiPanel.StatusBarFrequency);
                ChkStatusFan.IsChecked = AppearanceService.IsUiPanelVisible(UiPanel.StatusBarFan);
                UpdateStatusFieldAvailability();
            }
            finally { _syncing = false; }
        }

        private void UpdateStatusFieldAvailability()
        {
            if (ChkUiStatusBar is null || StatusFieldsGrid is null) return;
            bool enabled = ChkUiStatusBar.IsOn;
            StatusFieldsGrid.Opacity = enabled ? 1.0 : 0.72;
            if (ChkStatusTemperature is not null) ChkStatusTemperature.IsEnabled = enabled;
            if (ChkStatusUsage is not null) ChkStatusUsage.IsEnabled = enabled;
            if (ChkStatusFrequency is not null) ChkStatusFrequency.IsEnabled = enabled;
            if (ChkStatusFan is not null) ChkStatusFan.IsEnabled = enabled;
            if (EmptyStatusHint is null) return;
            var hint = enabled && !AppearanceService.UiPanels.AnyStatusFieldVisible
                ? Visibility.Visible
                : Visibility.Collapsed;
            if (EmptyStatusHint.Visibility == hint) return;
            EmptyStatusHint.Visibility = hint;
            if (IsLoaded) App.CurrentShell?.RefitCurrentPageHeight();
        }

        // ── Appearance mode ──────────────────────────────────────────────────────
        private void DarkTile_Click(object sender, RoutedEventArgs e) => SelectTheme(AppearanceTheme.Dark);

        private void LightTile_Click(object sender, RoutedEventArgs e) => SelectTheme(AppearanceTheme.Light);

        private void SystemTile_Click(object sender, RoutedEventArgs e) => SelectTheme(AppearanceTheme.System);

        private void SelectTheme(AppearanceTheme theme)
        {
            if (AppearanceService.Theme != theme) AppearanceService.SetTheme(theme);
            SyncFromState();
        }

        // ── Window style ─────────────────────────────────────────────────────────
        private void Win11Tile_Click(object sender, RoutedEventArgs e) => SelectWindowStyle(WindowStyleKind.Windows11);

        private void Win10Tile_Click(object sender, RoutedEventArgs e) => SelectWindowStyle(WindowStyleKind.Windows10);

        private void SelectWindowStyle(WindowStyleKind style)
        {
            if (AppearanceService.WindowStyle != style) AppearanceService.SetWindowStyle(style);
            SyncFromState();
        }

        // ── Material ─────────────────────────────────────────────────────────────
        private void Material_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncing) return;
            if (CmbMaterial.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
            if (!Enum.TryParse(tag, ignoreCase: true, out AppearanceMaterial material)) return;

            AppearanceService.SetMaterial(material);
            // The service may have downgraded an unsupported choice to Solid; reflect that.
            SyncFromState();
        }

        // ── Accent colour ────────────────────────────────────────────────────────
        private void Accent_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncing) return;
            if (CmbAccent.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
            if (!Enum.TryParse(tag, ignoreCase: true, out AccentMode mode)) return;

            // "Custom" without a fresh pick keeps the current colour (e.g. back from System).
            AppearanceService.SetAccent(mode, AppearanceService.AccentColor);
            SyncFromState();

            if (mode == AccentMode.Custom) OpenAccentFlyout();
        }

        /// <summary>Opens the accent flyout; a closed / not-yet-realised flyout is not an error.</summary>
        private void OpenAccentFlyout()
        {
            try
            {
                if (BtnAccentSwatch?.Flyout is { } flyout) flyout.ShowAt(BtnAccentSwatch);
            }
            catch (Exception ex)
            {
                ShellLog.Write("appearance", $"accent flyout open failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        private void CreatePresetSwatches()
        {
            foreach (var child in AccentPresets.Children)
            {
                if (child is not Button button || button.Tag is not string hex || !TryParseHex(hex, out Color colour)) continue;
                // The check uses the foreground of a light or dark theme for contrast.
                var check = new FontIcon
                {
                    Style = (Style)Resources["SwatchMark"],
                    Opacity = 0,
                    OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(140) },
                };
                AutomationProperties.SetAccessibilityView(check, AccessibilityView.Raw);
                AutomationProperties.SetHelpText(button, hex);
                button.Content = new Border
                {
                    Width = 24,
                    Height = 24,
                    CornerRadius = new CornerRadius(12),
                    RequestedTheme = 299 * colour.R + 587 * colour.G + 114 * colour.B > 150000
                        ? ElementTheme.Light
                        : ElementTheme.Dark,
                    Background = new SolidColorBrush(colour),
                    Child = check,
                };
            }
        }

        private void PresetAccent_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.Tag is not string hex) return;
            if (!TryParseHex(hex, out Color color)) return;

            AppearanceService.SetAccent(AccentMode.Custom, color);
            SyncFromState();
        }

        /// <summary>
        /// Ring drag / click. Applied live; persisted when the flyout closes so the state file
        /// is not rewritten on every pointer move.
        /// </summary>
        private void AccentSpectrum_ColorChanged(ColorSpectrum sender, ColorChangedEventArgs args)
        {
            if (_syncing) return;

            if (args.NewColor.Equals(AppearanceService.AccentColor)) return;
            _accentPending = true;
            AppearanceService.SetAccent(AccentMode.Custom, args.NewColor, persist: false);

            _syncing = true;
            try
            {
                CmbAccent.SelectedIndex = (int)AccentMode.Custom;
                if (AccentHexBox is not null) AccentHexBox.Text = ToHex(args.NewColor);
            }
            finally { _syncing = false; }

            UpdateAccentSwatch(ToHex(args.NewColor));
        }

        /// <summary>Hex box: accepts "#RRGGBB" (or RRGGBB) and drives the same custom colour.</summary>
        private void AccentHexBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_syncing || AccentHexBox is null) return;

            string text = (AccentHexBox.Text ?? string.Empty).Trim();
            if (text.Length == 0) return;
            if (!text.StartsWith('#')) text = "#" + text;
            if (!TryParseHex(text, out Color color)) return;

            // TextChanged may be raised after a programmatic text assignment.
            if (color.Equals(AppearanceService.AccentColor)) return;
            _accentPending = true;
            AppearanceService.SetAccent(AccentMode.Custom, color, persist: false);

            _syncing = true;
            try
            {
                CmbAccent.SelectedIndex = (int)AccentMode.Custom;
                if (AccentSpectrum is not null) AccentSpectrum.Color = color;
            }
            finally { _syncing = false; }

            UpdateAccentSwatch(text);
        }

        /// <summary>Typing garbage leaves the box showing it; restore the real value on blur.</summary>
        private void AccentHexBox_LostFocus(object sender, RoutedEventArgs e) => SyncFromState();

        private void AccentFlyout_Closed(object? sender, object e)
        {
            if (!_accentPending) return;
            _accentPending = false;
            AppearanceService.SetAccent(AccentMode.Custom, AppearanceService.AccentColor);
        }

        // ── State → UI ───────────────────────────────────────────────────────────
        private void SyncFromState()
        {
            if (CmbMaterial is null || CmbAccent is null) return;

            _syncing = true;
            try
            {
                RoundedCorners.IsChecked = IsWin11StyleSelected;
                SquareCorners.IsChecked = IsWin10StyleSelected;
                CmbMaterial.SelectedIndex = (int)AppearanceService.Material;
                CmbAccent.SelectedIndex = (int)AppearanceService.AccentMode;
                UpdateMaterialAvailability();
            }
            finally { _syncing = false; }

            SyncUiPanels();
            UpdateAccentPreview();
            Bindings.Update();
        }

        /// <summary>
        /// Grey out (IsEnabled = false) every material the OS cannot draw and explain the
        /// reason in a visible hint plus the item/row tooltip. Entries stay in the list.
        /// </summary>
        private void UpdateMaterialAvailability()
        {
            bool mica = AppearanceService.IsMaterialSupported(AppearanceMaterial.Mica);
            bool acrylic = AppearanceService.IsMaterialSupported(AppearanceMaterial.Acrylic);

            MaterialMicaItem.IsEnabled = mica;
            MaterialAcrylicItem.IsEnabled = acrylic;

            string micaReason = Loc.T("Mica is not available on this system, so the window uses a solid colour.");
            string acrylicReason = Loc.T("Acrylic is not available on this system, so the window uses a solid colour.");

            ToolTipService.SetToolTip(MaterialMicaItem, mica ? null : micaReason);
            ToolTipService.SetToolTip(MaterialAcrylicItem, acrylic ? null : acrylicReason);

            string? blocked = !mica && !acrylic
                ? Loc.T("Neither Mica nor acrylic is available on this system: the window uses a solid colour.")
                : !mica ? micaReason
                : !acrylic ? acrylicReason
                : null;

            TxtMaterialHint.Text = blocked ?? string.Empty;
            TxtMaterialHint.Visibility = blocked is null ? Visibility.Collapsed : Visibility.Visible;
            ToolTipService.SetToolTip(CmbMaterial, blocked);
        }

        /// <summary>Swatch fill + flyout title/hex/ring mirror the effective accent colour.</summary>
        private void UpdateAccentPreview()
        {
            Color color = AppearanceService.AccentColor;
            string hex = ToHex(color);

            _syncing = true;
            try
            {
                if (TxtAccentPickerTitle is not null)
                    TxtAccentPickerTitle.Text = Loc.T("Pick an accent colour.");
                if (AccentSpectrum is not null) AccentSpectrum.Color = color;
                if (AccentHexBox is not null && !string.Equals(AccentHexBox.Text, hex, StringComparison.OrdinalIgnoreCase))
                    AccentHexBox.Text = hex;
            }
            catch
            {
                // The flyout content is not realised until the flyout is first opened.
            }
            finally { _syncing = false; }

            UpdateAccentSwatch(hex);
        }

        private void UpdateAccentSwatch(string hex)
        {
            if (AccentSwatchFill is null) return;
            AccentSwatchFill.Background = new SolidColorBrush(AppearanceService.AccentColor);
            AutomationProperties.SetItemStatus(BtnAccentSwatch, hex);
            foreach (var child in AccentPresets.Children)
            {
                if (child is not Button { Content: Border { Child: FontIcon check }, Tag: string preset } button) continue;
                bool selected = string.Equals(hex, preset, StringComparison.OrdinalIgnoreCase);
                check.Opacity = selected ? 1 : 0;
                AutomationProperties.SetItemStatus(button, SelectionText(selected));
            }
        }

        private static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

        private static bool TryParseHex(string? hex, out Color color)
        {
            color = AppearanceService.AccentColor;
            if (string.IsNullOrWhiteSpace(hex)) return false;
            string value = hex.Trim().TrimStart('#');
            if (value.Length == 6) value = "FF" + value;
            if (value.Length != 8) return false;
            try
            {
                color = Color.FromArgb(
                    Convert.ToByte(value[0..2], 16),
                    Convert.ToByte(value[2..4], 16),
                    Convert.ToByte(value[4..6], 16),
                    Convert.ToByte(value[6..8], 16));
                return true;
            }
            catch { return false; }
        }
    }
}
