// Fans page (S4) code-behind — ported from PreySense.Frontend\Views\FanCurveWindow.xaml.cs.
//
// Live model write-back: FanCurveCanvas mutates the arrays it is given, and those arrays ARE
// _profile.Curve.CpuCurve.Temps / .Duties / GpuCurve.GpuTemps / .Duties. So every pointer move
// writes straight into the ViewModel's curve arrays (no copy, no deferred commit); Apply only
// persists them via Vm.SaveFanProfile + Vm.SaveForegroundFanBindings + Vm.ApplyFanProfileAsync.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Predex.WinUI.Controls;
using Predex.WinUI.Services;
using PreySense.Core.Services;
using PreySense.Frontend.Services;
using PreySense.Frontend.ViewModels;
using PreySense.Mode;

namespace Predex.WinUI.Pages
{
    /// <summary>
    /// Fan curve page: profile-mode picker, segmented control-mode selector, CPU+GPU drag editors,
    /// ramp/hysteresis parameters, foreground process bindings, live telemetry markers, and Apply / Restore.
    /// </summary>
    public sealed partial class FansPage : Page, INotifyPropertyChanged, IPredexPage
    {
        // Same order as MainViewModel.FanCurveModeNames (Eco / Quiet / Balanced / Performance / Turbo).
        private static readonly byte[] Modes = [6, 0, 1, 4, 5];

        private const string LockedHintSource = "Switch to Custom or Curve mode to edit the curve.";
        private const string DragHintSource = "Drag a point to change its duty; x is temperature 20–110 °C.";

        private readonly DispatcherQueue? _dispatcher;
        private readonly PropertyChangedSubscription _vmSubscription = new();
        private readonly Dictionary<byte, FanCurveProfile> _drafts = new();
        private readonly Dictionary<byte, string> _bindingDrafts = new();

        private MainViewModel? _vm;
        private FanCurveProfile _profile = new();
        private FanControlMode _selectedControlMode = FanControlMode.Auto;
        private byte _mode = 1;                 // Balanced
        private bool _loading = true;           // true until OnLoaded has loaded the profile
        private bool _applying;
        private DispatcherQueueTimer? _autoApplyTimer;

        public FansPage()
        {
            InitializeComponent();
            _dispatcher = DispatcherQueue ?? DispatcherQueue.GetForCurrentThread();

            CpuChart.CurveEdited += OnChartCurveEdited;
            CpuChart.EditCompleted += OnChartEditCompleted;
            CpuChart.SelectionChanged += OnChartSelectionChanged;
            GpuChart.CurveEdited += OnChartCurveEdited;
            GpuChart.EditCompleted += OnChartEditCompleted;
            GpuChart.SelectionChanged += OnChartSelectionChanged;
            ClampOption.Checked += OnClampOptionChanged;
            ClampOption.Unchecked += OnClampOptionChanged;

            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        /// <summary>Assigned by the shell before the page is shown (page contract).</summary>
        public MainViewModel? Vm
        {
            get => _vm;
            set
            {
                if (ReferenceEquals(_vm, value)) return;
                _vm = value;
                if (_vm is null)
                {
                    _vmSubscription.Detach();
                    try { Bindings.StopTracking(); } catch { }
                    return;
                }
                _vmSubscription.Attach(_vm, OnVmPropertyChanged);
                RaiseFanTexts();
            }
        }

        public string CpuFanText => _vm?.CpuFanText ?? "—";

        public string GpuFanText => _vm?.GpuFanText ?? "—";

        public string ForegroundBindingsTooltip =>
            Loc.T("Applies this profile's fan curve automatically while any listed process is in the foreground.");

        public bool IsAutoModeSelected => _selectedControlMode == FanControlMode.Auto;
        public bool IsMaxModeSelected => _selectedControlMode == FanControlMode.Max;
        public bool IsCustomModeSelected => _selectedControlMode == FanControlMode.Custom;
        public bool IsCurveModeSelected => _selectedControlMode == FanControlMode.Curve;

        private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_dispatcher is { } queue && !queue.HasThreadAccess)
            {
                queue.TryEnqueue(() => HandleVmPropertyChanged(e.PropertyName));
                return;
            }
            HandleVmPropertyChanged(e.PropertyName);
        }

        private void HandleVmPropertyChanged(string? propertyName)
        {
            if (propertyName is nameof(MainViewModel.CpuFanText) or nameof(MainViewModel.GpuFanText))
                RaiseFanTexts();
        }

        private void RaiseFanTexts()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CpuFanText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GpuFanText)));
        }

        // ── Bindable page state (x:Bind targets) ────────────────────────────────

        private string _editingHint = string.Empty;
        private bool _editorEnabled;
        private double _editorOpacity = 1.0;
        private Visibility _lockedHintVisibility = Visibility.Collapsed;
        private string _editorTooltip = string.Empty;

        private string _cpuPointText = string.Empty;
        private string _gpuPointText = string.Empty;

        public string EditingHint { get => _editingHint; private set => SetField(ref _editingHint, value); }

        /// <summary>False in Auto / Max: the whole editor block is greyed out.</summary>
        public bool EditorEnabled { get => _editorEnabled; private set => SetField(ref _editorEnabled, value); }

        public double EditorOpacity { get => _editorOpacity; private set => SetField(ref _editorOpacity, value); }

        public Visibility LockedHintVisibility { get => _lockedHintVisibility; private set => SetField(ref _lockedHintVisibility, value); }

        public string EditorTooltip { get => _editorTooltip; private set => SetField(ref _editorTooltip, value); }

        public string CpuPointText { get => _cpuPointText; private set => SetField(ref _cpuPointText, value); }

        public string GpuPointText { get => _gpuPointText; private set => SetField(ref _gpuPointText, value); }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        // ── Lifetime ────────────────────────────────────────────────────────────

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_vm is null) Vm = TryGetShellViewModel();
            _vmSubscription.Attach(_vm, OnVmPropertyChanged);

            LocalizationService.LanguageChanged -= OnLanguageChanged;
            LocalizationService.LanguageChanged += OnLanguageChanged;

            AppearanceService.AccentChanged -= OnAccentChanged;
            AppearanceService.AccentChanged += OnAccentChanged;

            TelemetryCoordinator.SnapshotAvailable -= OnTelemetrySnapshot;
            TelemetryCoordinator.SnapshotAvailable += OnTelemetrySnapshot;
            ApplyChartTemperatures(TelemetryCoordinator.CurrentSnapshot);

            if (Vm is null)
            {
                _loading = false;
                RefreshHints();
                return;
            }

            _loading = true;
            PopulateProfileCombo(_mode);
            _mode = SafeMode();
            int index = Array.IndexOf(Modes, _mode);
            ProfileCombo.SelectedIndex = index >= 0 ? index : 2;

            LoadProfile();
            _loading = false;

            CpuChart.DeviceLabel = Loc.T("CPU Fan");
            GpuChart.DeviceLabel = Loc.T("GPU Fan");
            RefreshHints();
            UpdateClampFromOption();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _autoApplyTimer?.Stop();
            _vmSubscription.Detach();
            LocalizationService.LanguageChanged -= OnLanguageChanged;
            AppearanceService.AccentChanged -= OnAccentChanged;
            TelemetryCoordinator.SnapshotAvailable -= OnTelemetrySnapshot;
        }

        private void OnAccentChanged(object? sender, EventArgs e)
            => _dispatcher?.TryEnqueue(() =>
            {
                CpuChart?.RefreshVisuals();
                GpuChart?.RefreshVisuals();
            });

        private void OnLanguageChanged(object? sender, EventArgs e)
        {
            if (Vm is not null)
            {
                bool wasLoading = _loading;
                _loading = true;
                try { PopulateProfileCombo(_mode); }
                finally { _loading = wasLoading; }
            }
            CpuChart.DeviceLabel = Loc.T("CPU Fan");
            GpuChart.DeviceLabel = Loc.T("GPU Fan");
            Bindings.Update();
            RefreshPointReadout();
            RefreshHints();
        }

        private void PopulateProfileCombo(byte activeMode)
        {
            if (Vm is null) return;
            ProfileCombo.ItemsSource = Vm.FanCurveModeNames.Select(Loc.T).ToArray();
            int index = Array.IndexOf(Modes, activeMode);
            ProfileCombo.SelectedIndex = index >= 0 ? index : 2;
        }

        private void OnTelemetrySnapshot(TelemetrySnapshot snapshot)
        {
            if (_dispatcher is { } queue && !queue.HasThreadAccess)
            {
                queue.TryEnqueue(() => ApplyChartTemperatures(snapshot));
                return;
            }
            ApplyChartTemperatures(snapshot);
        }

        private void ApplyChartTemperatures(TelemetrySnapshot snapshot)
        {
            if (CpuChart is null || GpuChart is null) return;
            if (!snapshot.IsValid)
            {
                CpuChart.CurrentTemperature = 0;
                GpuChart.CurrentTemperature = 0;
                return;
            }
            CpuChart.CurrentTemperature = snapshot.CpuTemp is > 0 and <= 125 ? snapshot.CpuTemp.Value : 0;
            GpuChart.CurrentTemperature = snapshot.GpuTemp is > 0 and <= 125 ? snapshot.GpuTemp.Value : 0;
        }

        private static MainViewModel? TryGetShellViewModel()
        {
            try { return App.CurrentShell?.ViewModel; }
            catch { return null; }
        }

        /// <summary>Mode the firmware actually reports (pipe cmd 33), not the optimistic UI state.</summary>
        private byte SafeMode()
        {
            try
            {
                if (Vm is { } vm && vm.TryGetPowerMode(out byte actual) && ProfileManager.IsSupportedMode(actual))
                    return actual;
            }
            catch { /* hardware unavailable → fall back to the saved mode */ }
            return Vm?.ActivePowerMode ?? 1;
        }

        // ── Profile loading ─────────────────────────────────────────────────────

        private void LoadProfile()
        {
            bool wasLoading = _loading;
            _loading = true;

            _profile = _drafts.TryGetValue(_mode, out FanCurveProfile? draft)
                ? draft.Copy()
                : Vm?.LoadFanProfile(_mode) ?? FanCurveProfile.CreateDefault(_mode);

            _profile.Normalize(_mode);

            SetControlModeSelection(_profile.ControlMode);
            RampUpBox.Value = _profile.Curve.RampUpPercentPerSecond;
            RampDownBox.Value = _profile.Curve.RampDownPercentPerSecond;
            HysteresisBox.Value = _profile.Curve.HysteresisCelsius;
            LoadForegroundBindingsForMode();
            SyncChartsFromProfile();
            CpuChart.SelectedIndex = -1;
            GpuChart.SelectedIndex = -1;
            _loading = wasLoading;

            RefreshPointReadout();
        }

        private void LoadForegroundBindingsForMode()
        {
            if (ForegroundBindingsBox is null) return;
            if (_bindingDrafts.TryGetValue(_mode, out string? draftText))
            {
                ForegroundBindingsBox.Text = draftText;
                return;
            }
            if (Vm is null)
            {
                ForegroundBindingsBox.Text = string.Empty;
                return;
            }
            IReadOnlyDictionary<string, byte> all = Vm.GetForegroundFanBindings();
            ForegroundBindingsBox.Text = string.Join(", ",
                all.Where(kv => kv.Value == _mode)
                   .Select(kv => kv.Key)
                   .OrderBy(name => name, StringComparer.OrdinalIgnoreCase));
        }

        /// <summary>Points both charts at the profile's live arrays (no copies).</summary>
        private void SyncChartsFromProfile()
        {
            ContinuousFanCurve curve = _profile.Curve;
            CpuChart.Temperatures = curve.CpuCurve.Temps;
            CpuChart.Duties = curve.CpuCurve.Duties;
            GpuChart.Temperatures = curve.GpuCurve.GpuTemps;
            GpuChart.Duties = curve.GpuCurve.GpuDuties;
        }

        private void SetControlModeSelection(FanControlMode mode)
        {
            if (_selectedControlMode == mode) return;
            _selectedControlMode = mode;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAutoModeSelected)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsMaxModeSelected)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCustomModeSelected)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCurveModeSelected)));
        }

        private static bool IsEditableMode(FanControlMode mode) =>
            mode is FanControlMode.Custom or FanControlMode.Curve;

        // ── Editing: the control already wrote into _profile's arrays ────────────

        private void OnChartCurveEdited(object? sender, EventArgs e)
        {
            if (_loading) return;
            _drafts[_mode] = _profile.Copy();
            RefreshPointReadout();
        }

        private void OnChartSelectionChanged(object? sender, EventArgs e) => RefreshPointReadout();

        private void OnChartEditCompleted(object? sender, EventArgs e)
        {
            if (_loading || _applying) return;
            if (AutoApplyOption?.IsChecked != true) return;
            ScheduleAutoApply();
        }

        private void ScheduleAutoApply()
        {
            _autoApplyTimer ??= DispatcherQueue.CreateTimer();
            _autoApplyTimer.Stop();
            _autoApplyTimer.Interval = TimeSpan.FromMilliseconds(500);
            _autoApplyTimer.IsRepeating = false;
            _autoApplyTimer.Tick -= OnAutoApplyTick;
            _autoApplyTimer.Tick += OnAutoApplyTick;
            _autoApplyTimer.Start();
        }

        private void OnAutoApplyTick(DispatcherQueueTimer sender, object args)
        {
            sender.Stop();
            _ = ApplyAsync();
        }

        private void RefreshPointReadout()
        {
            CpuPointText = FormatPoint(CpuChart);
            GpuPointText = FormatPoint(GpuChart);
        }

        private static string FormatPoint(FanCurveCanvas chart)
        {
            int index = chart.SelectedIndex;
            if (index < 0) return string.Empty;
            if (chart.Temperatures is not { } temps || chart.Duties is not { } duties) return string.Empty;
            if (index >= temps.Length || index >= duties.Length) return string.Empty;
            return $"{Loc.T("Selected Point")}: {temps[index]} °C / {duties[index]} %";
        }

        private void OnClampOptionChanged(object sender, RoutedEventArgs e) => UpdateClampFromOption();

        private void UpdateClampFromOption()
        {
            bool snap = ClampOption?.IsChecked == true;
            CpuChart.SnapToGrid = snap;
            GpuChart.SnapToGrid = snap;
        }

        private void CurveField_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
        {
            if (_loading || double.IsNaN(sender.Value)) return;
            ContinuousFanCurve curve = _profile.Curve;
            if (ReferenceEquals(sender, RampUpBox))
                curve.RampUpPercentPerSecond = (int)Math.Round(sender.Value);
            else if (ReferenceEquals(sender, RampDownBox))
                curve.RampDownPercentPerSecond = (int)Math.Round(sender.Value);
            else if (ReferenceEquals(sender, HysteresisBox))
                curve.HysteresisCelsius = (int)Math.Round(sender.Value);
            else
                return;
            _drafts[_mode] = _profile.Copy();
        }

        private void ForegroundBindingsBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_loading) return;
            _bindingDrafts[_mode] = ForegroundBindingsBox.Text ?? string.Empty;
        }

        // ── Mode / hint state ───────────────────────────────────────────────────

        private void ModeButton_Click(object sender, RoutedEventArgs e)
        {
            if (_loading || _applying) return;
            if (sender is not FrameworkElement { Tag: string tag } ||
                !Enum.TryParse(tag, out FanControlMode mode))
            {
                return;
            }
            SelectControlMode(mode);
        }

        private void SelectControlMode(FanControlMode mode)
        {
            SetControlModeSelection(mode);
            RefreshEditorState();

            if (_applying || mode == _profile.ControlMode) return;
            _ = ApplyControlModeAsync(mode);
        }

        private async Task ApplyControlModeAsync(FanControlMode mode)
        {
            if (_applying) return;
            if (Vm is not { } vm)
            {
                ShowError(new InvalidOperationException(
                    Loc.T("Fan settings are unavailable: the shell ViewModel is missing.")));
                return;
            }

            FanControlMode previous = _profile.ControlMode;
            _applying = true;
            RefreshEditorState();

            try
            {
                _profile.ControlMode = mode;
                _profile.Normalize(_mode);
                _drafts[_mode] = _profile.Copy();

                byte operatingMode = _mode;
                FanCurveProfile snapshot = _profile.Copy();
                await Task.Run(() => vm.SaveFanProfile(operatingMode, snapshot));
                await vm.ApplyFanProfileAsync();

                ShellLog.Write("fans",
                    $"controlMode {previous} -> {mode} applied for operating mode {operatingMode}");
                RefreshHints();
            }
            catch (Exception ex)
            {
                _profile.ControlMode = previous;
                _drafts[_mode] = _profile.Copy();
                SetControlModeSelection(previous);
                ShellLog.Write("fans",
                    $"controlMode {previous} -> {mode} FAILED, rolled back: {ex.Message}");
                ShowError(ex);
            }
            finally
            {
                _applying = false;
                RefreshEditorState();
            }
        }

        private void ProfileCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || _applying) return;
            int index = ProfileCombo.SelectedIndex;
            if (index < 0 || index >= Modes.Length) return;
            byte next = Modes[index];
            if (next == _mode) return;

            _drafts[_mode] = _profile.Copy();
            if (ForegroundBindingsBox is not null)
                _bindingDrafts[_mode] = ForegroundBindingsBox.Text ?? string.Empty;
            _mode = next;
            LoadProfile();
            RefreshHints();
        }

        private void RefreshHints()
        {
            byte actual = SafeMode();
            string editing = Loc.T(ProfileManager.ModeToProfileName(_mode));
            EditingHint = _mode == actual
                ? LocalizationService.Format("Editing: {0} (current mode)", editing)
                : LocalizationService.Format("Editing: {0} — current mode is {1}",
                    editing, Loc.T(ProfileManager.ModeToProfileName(actual)));

            RefreshEditorState();
        }

        private void RefreshEditorState()
        {
            bool editable = IsEditableMode(_selectedControlMode) && !_applying;
            EditorEnabled = editable;
            EditorOpacity = editable ? 1.0 : 0.45;
            LockedHintVisibility = editable ? Visibility.Collapsed : Visibility.Visible;
            EditorTooltip = Loc.T(editable ? DragHintSource : LockedHintSource);
            ApplyButton.IsEnabled = !_applying;
            RestoreButton.IsEnabled = !_applying;
            ProfileCombo.IsEnabled = !_applying;
            ModeRow.IsEnabled = !_applying;
        }

        // ── Apply / Restore ─────────────────────────────────────────────────────

        private async void Apply_Click(object sender, RoutedEventArgs e) => await ApplyAsync();

        private async void Restore_Click(object sender, RoutedEventArgs e)
        {
            if (_applying) return;

            FanCurveProfile defaults = FanCurveProfile.CreateDefault(_mode);
            defaults.ControlMode = FanControlMode.Curve;
            defaults.Curve.CpuCurve = GHelperFanCurve.Default(_mode);
            defaults.Curve.GpuCurve = GHelperFanCurve.Default(_mode);
            _drafts[_mode] = defaults;
            _profile = defaults.Copy();
            _profile.Normalize(_mode);

            bool wasLoading = _loading;
            _loading = true;
            try
            {
                SetControlModeSelection(_profile.ControlMode);
                RampUpBox.Value = _profile.Curve.RampUpPercentPerSecond;
                RampDownBox.Value = _profile.Curve.RampDownPercentPerSecond;
                HysteresisBox.Value = _profile.Curve.HysteresisCelsius;
                SyncChartsFromProfile();
                RefreshPointReadout();
            }
            finally { _loading = wasLoading; }
            RefreshEditorState();

            await ApplyAsync();
        }

        private async Task ApplyAsync()
        {
            if (_applying) return;
            _applying = true;
            RefreshEditorState();
            ErrorText.Visibility = Visibility.Collapsed;

            try
            {
                _profile.ControlMode = _selectedControlMode;
                if (!double.IsNaN(RampUpBox.Value)) _profile.Curve.RampUpPercentPerSecond = (int)Math.Round(RampUpBox.Value);
                if (!double.IsNaN(RampDownBox.Value)) _profile.Curve.RampDownPercentPerSecond = (int)Math.Round(RampDownBox.Value);
                if (!double.IsNaN(HysteresisBox.Value)) _profile.Curve.HysteresisCelsius = (int)Math.Round(HysteresisBox.Value);
                _profile.Normalize(_mode);

                if (Vm is not { } vm)
                {
                    ShowError(new InvalidOperationException(Loc.T("Fan settings are unavailable: the shell ViewModel is missing.")));
                    return;
                }

                byte mode = _mode;
                FanCurveProfile snapshot = _profile.Copy();
                _bindingDrafts[mode] = ForegroundBindingsBox?.Text ?? string.Empty;

                var mergedBindings = new Dictionary<string, byte>(
                    vm.GetForegroundFanBindings(),
                    StringComparer.OrdinalIgnoreCase);

                foreach (var (draftMode, text) in _bindingDrafts)
                {
                    foreach (string existing in mergedBindings
                        .Where(kv => kv.Value == draftMode)
                        .Select(kv => kv.Key)
                        .ToList())
                    {
                        mergedBindings.Remove(existing);
                    }

                    foreach (string process in ParseForegroundProcesses(text))
                    {
                        mergedBindings[process] = draftMode;
                    }
                }

                await Task.Run(() =>
                {
                    vm.SaveFanProfile(mode, snapshot);
                    vm.SaveForegroundFanBindings(mergedBindings);
                });
                await vm.ApplyFanProfileAsync();

                _bindingDrafts.Clear();
                _drafts[mode] = _profile.Copy();
                SetControlModeSelection(_profile.ControlMode);
                SyncChartsFromProfile();
                RefreshPointReadout();
                RefreshHints();
            }
            catch (Exception ex)
            {
                ShowError(ex);
            }
            finally
            {
                _applying = false;
                RefreshEditorState();
            }
        }

        private static IEnumerable<string> ParseForegroundProcesses(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) yield break;

            string[] tokens = text.Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            foreach (string raw in tokens)
            {
                string name = Path.GetFileName(raw.Trim());
                if (name.Length == 0) continue;
                if (!name.Contains('.', StringComparison.Ordinal))
                    name += ".exe";
                yield return name;
            }
        }

        private void ShowError(Exception error)
        {
            ErrorText.Text = LocalizationService.Format("Fan operation failed: {0}", error.Message);
            ErrorText.Visibility = Visibility.Visible;
        }
    }
}
