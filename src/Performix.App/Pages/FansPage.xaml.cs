// Fans page (S4) code-behind — ported from PreySense.Frontend\Views\FanCurveWindow.xaml.cs.
//
// Live model write-back: FanCurveCanvas mutates the arrays it is given, and those arrays ARE
// _profile.Curve.CpuCurve.Temps / .Duties / GpuCurve.GpuTemps / .Duties. So every pointer move
// writes straight into the ViewModel's curve arrays (no copy, no deferred commit); Apply only
// persists them via FanCurveStorage.SaveAndApplyAsync.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Predex.WinUI.Controls;
using Predex.WinUI.Controls.Pure;
using Predex.WinUI.Services;
using PreySense.Core.Configuration;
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
        private readonly Dictionary<byte, FanCurveEditHistory> _histories = new();
        private readonly bool _hasRpmCalibration = HasRpmCalibration();
        private bool _syncingPoint;
        private readonly Dictionary<byte, string> _bindingDrafts = new();

        private MainViewModel? _vm;
        private FanCurveProfile _profile = new();
        private FanControlMode _selectedControlMode = FanControlMode.Auto;
        private byte _mode = 1;                 // Balanced
        private bool _loading = true;           // true until OnLoaded has loaded the profile
        private bool _applying;
        private CancellationTokenSource? _autoApply;
        private byte? _actualMode;
        private int _loadVersion;
        private bool _editing;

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
            AutoApplyOption.Unchecked += (_, _) => CancelAutoApply();
            var choices = Enumerable.Range(1, GHelperFanCurve.PointCount).Select(i => $"#{i}").ToArray();
            CpuIndex.ItemsSource = choices;
            GpuIndex.ItemsSource = choices;

            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            Loc.TrackPage(this, OnLanguageChanged);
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
                    CancelAutoApply();
                    ++_loadVersion;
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
            if (propertyName == nameof(MainViewModel.ActivePowerMode) && Vm is { } vm && IsLoaded)
            {
                ++_loadVersion;
                _actualMode = ProfileManager.IsSupportedMode(vm.ActivePowerMode) ? vm.ActivePowerMode : null;
                RefreshHints();
            }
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

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_vm is null) Vm = TryGetShellViewModel();
            _vmSubscription.Attach(_vm, OnVmPropertyChanged);


            AppearanceService.AccentChanged -= OnAccentChanged;
            AppearanceService.AccentChanged += OnAccentChanged;

            TelemetryCoordinator.SnapshotAvailable -= OnTelemetrySnapshot;
            TelemetryCoordinator.SnapshotAvailable += OnTelemetrySnapshot;
            ApplyChartTemperatures(TelemetryCoordinator.CurrentSnapshot);

            if (Vm is not { } vm)
            {
                _loading = false;
                RefreshHints();
                return;
            }

            int load = ++_loadVersion;
            _actualMode = ProfileManager.IsSupportedMode(vm.ActivePowerMode) ? vm.ActivePowerMode : null;
            if (!_editing && !_applying) _mode = _actualMode ?? 1;
            _loading = true;
            PopulateProfileCombo(_mode);

            LoadProfile();
            _loading = false;

            CpuChart.DeviceLabel = Loc.T("CPU Fan");
            GpuChart.DeviceLabel = Loc.T("GPU Fan");
            RefreshHints();
            UpdateClampFromOption();

            // Read the pipe/WMI once off the UI thread. A late read must never switch
            // profiles after the user has selected one or started editing.
            byte? actual = await Task.Run(() => ReadHardwareMode(vm));
            if (load != _loadVersion || !ReferenceEquals(vm, Vm) || !IsLoaded || !actual.HasValue) return;
            _actualMode = actual;
            if (!_editing && !_applying && _mode != actual.Value && !ProfileCombo.IsDropDownOpen)
            {
                _loading = true;
                _mode = actual.Value;
                ProfileCombo.SelectedIndex = Array.IndexOf(Modes, _mode);
                LoadProfile();
                _loading = false;
            }
            RefreshHints();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            ++_loadVersion;
            CancelAutoApply();
            _vmSubscription.Detach();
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
            if (!snapshot.IsValid || TelemetryCoordinator.IsThermalExpired())
            {
                CpuChart.CurrentTemperature = 0;
                GpuChart.CurrentTemperature = 0;
                RefreshPreview();
                return;
            }
            CpuChart.CurrentTemperature = snapshot.CpuTemp is > 0 and <= 125 ? snapshot.CpuTemp.Value : 0;
            GpuChart.CurrentTemperature = snapshot.GpuTemp is > 0 and <= 125 ? snapshot.GpuTemp.Value : 0;
            RefreshPreview();
        }

        private static MainViewModel? TryGetShellViewModel()
        {
            try { return App.CurrentShell?.ViewModel; }
            catch { return null; }
        }

        /// <summary>Mode the firmware actually reports (pipe cmd 33), not the optimistic UI state.</summary>
        private static byte? ReadHardwareMode(MainViewModel vm)
        {
            try
            {
                if (vm.TryGetPowerMode(out byte actual) && ProfileManager.IsSupportedMode(actual))
                    return actual;
            }
            catch { /* hardware unavailable → fall back to the saved mode */ }
            return null;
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
            if (draft is null || !_histories.ContainsKey(_mode))
                _histories[_mode] = new FanCurveEditHistory(_profile.Curve);

            SetControlModeSelection(_profile.ControlMode);
            RampUpBox.Value = _profile.Curve.RampUpPercentPerSecond;
            RampDownBox.Value = _profile.Curve.RampDownPercentPerSecond;
            HysteresisBox.Value = _profile.Curve.HysteresisCelsius;
            LoadForegroundBindingsForMode();
            SyncChartsFromProfile();
            CpuChart.SelectedIndex = 0;
            GpuChart.SelectedIndex = 0;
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
            CpuChart.SetCurve(curve.CpuCurve.Temps, curve.CpuCurve.Duties);
            GpuChart.SetCurve(curve.GpuCurve.GpuTemps, curve.GpuCurve.GpuDuties);
            RefreshComparison();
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
            _editing = true;
            CancelAutoApply();
            RefreshPointReadout();
        }

        private void OnChartSelectionChanged(object? sender, EventArgs e) => RefreshPointReadout();

        private void OnChartEditCompleted(object? sender, EventArgs e)
        {
            if (_loading || _applying) return;
            RecordCurve();
            ScheduleAutoApply();
        }

        private async void ScheduleAutoApply()
        {
            if (AutoApplyOption?.IsChecked != true) return;
            CancelAutoApply();
            using var pending = new CancellationTokenSource();
            _autoApply = pending;
            byte mode = _mode;
            var snapshot = _profile.Copy();
            try
            {
                await Task.Delay(500, pending.Token);
                if (pending.IsCancellationRequested || !IsLoaded || _mode != mode ||
                    _loading || _applying || AutoApplyOption.IsChecked != true) return;
                _autoApply = null;
                await ApplyAsync(snapshot);
            }
            catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
            finally
            {
                if (ReferenceEquals(_autoApply, pending)) _autoApply = null;
            }
        }

        private void CancelAutoApply()
        {
            _autoApply?.Cancel();
            _autoApply = null;
        }

        private void RefreshPointReadout()
        {
            if (_syncingPoint) return;
            _syncingPoint = true;
            try
            {
                SyncPoint(CpuChart, CpuIndex, CpuDegrees, CpuPercent);
                SyncPoint(GpuChart, GpuIndex, GpuDegrees, GpuPercent);
            }
            finally { _syncingPoint = false; }
            RefreshPreview();
        }

        private static void SyncPoint(FanCurveCanvas chart, ComboBox picker, NumberBox degrees, NumberBox percent)
        {
            int i = chart.SelectedIndex;
            picker.SelectedIndex = i;
            if (i < 0 || chart.Temperatures is not { } temps || chart.Duties is not { } duties ||
                i >= temps.Length || i >= duties.Length)
            {
                degrees.IsEnabled = percent.IsEnabled = false;
                degrees.Value = percent.Value = double.NaN;
                return;
            }
            degrees.IsEnabled = percent.IsEnabled = true;
            var (min, max) = FanCurveMath.TemperatureBounds(temps, i);
            if (min > degrees.Maximum) degrees.Maximum = max;
            degrees.Minimum = min;
            degrees.Maximum = max;
            degrees.Value = temps[i];
            percent.Value = duties[i];
        }

        private void PointIndex_Changed(object sender, SelectionChangedEventArgs args)
        {
            if (_loading || _syncingPoint || _applying || sender is not ComboBox picker) return;
            var chart = picker == CpuIndex ? CpuChart : GpuChart;
            chart.SelectedIndex = picker.SelectedIndex;
        }

        private void PointValue_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
        {
            if (_loading || _syncingPoint || _applying || !EditorEnabled) return;
            if (double.IsFinite(sender.Value))
            {
                var chart = sender == CpuDegrees || sender == CpuPercent ? CpuChart : GpuChart;
                int value = (int)Math.Round(sender.Value, MidpointRounding.AwayFromZero);
                if (sender == CpuDegrees || sender == GpuDegrees) chart.SetSelectedPoint(value, null);
                else chart.SetSelectedPoint(null, value);
            }
            RefreshPointReadout();
        }

        private static bool HasRpmCalibration()
        {
            try
            {
                string? model = Microsoft.Win32.Registry.GetValue(
                    @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName", null) as string;
                return model?.Trim().EndsWith("PH317-55", StringComparison.OrdinalIgnoreCase) == true;
            }
            catch (Exception) { return false; }
        }

        private void RefreshPreview()
        {
            CpuPointText = Preview(CpuChart);
            GpuPointText = Preview(GpuChart);
        }

        private string Preview(FanCurveCanvas chart)
        {
            if (chart.CurrentTemperature is < 20 or > 110 || chart.Temperatures is null ||
                chart.Duties is null) return string.Empty;
            int temperature = (int)Math.Round(chart.CurrentTemperature);
            int duty = FanCurveMath.Interpolate(chart.Temperatures, chart.Duties, temperature);
            string preview = $"{temperature} °C · {duty}%";
            return _hasRpmCalibration ? $"{preview} · ≈{FanRpmCalibration.DutyToRpm(duty)} RPM" : preview;
        }

        private void Compare_Click(object sender, RoutedEventArgs e) => RefreshComparison();

        private void RefreshComparison()
        {
            if (!_histories.TryGetValue(_mode, out var history)) return;
            bool show = CompareOption.IsChecked == true;
            var original = history.Original;
            CpuChart.SetComparison(original.CpuCurve.Temps, original.CpuCurve.Duties, show);
            GpuChart.SetComparison(original.GpuCurve.GpuTemps, original.GpuCurve.GpuDuties, show);
        }

        private void RecordCurve()
        {
            _drafts[_mode] = _profile.Copy();
            if (_histories.TryGetValue(_mode, out var history)) history.Record(_profile.Curve);
            RefreshHistoryButtons();
        }

        private void RefreshHistoryButtons()
        {
            _histories.TryGetValue(_mode, out var history);
            UndoButton.IsEnabled = EditorEnabled && history?.CanUndo == true;
            RedoButton.IsEnabled = EditorEnabled && history?.CanRedo == true;
        }

        private void History_Click(object sender, RoutedEventArgs e)
        {
            if (_loading || _applying || !EditorEnabled || !_histories.TryGetValue(_mode, out var history)) return;
            var curve = ReferenceEquals(sender, UndoButton) ? history.Undo() : history.Redo();
            if (curve is null) return;
            CancelAutoApply();
            _loading = true;
            try
            {
                _profile.Curve = curve;
                RampUpBox.Value = curve.RampUpPercentPerSecond;
                RampDownBox.Value = curve.RampDownPercentPerSecond;
                HysteresisBox.Value = curve.HysteresisCelsius;
                SyncChartsFromProfile();
                RefreshPointReadout();
                _drafts[_mode] = _profile.Copy();
                RefreshHistoryButtons();
            }
            finally { _loading = false; }
            ScheduleAutoApply();

            if (!new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) return;
            foreach (var chart in new[] { CpuChart, GpuChart })
            {
                var visual = ElementCompositionPreview.GetElementVisual(chart);
                var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
                fade.InsertKeyFrame(0, 0.55f);
                fade.InsertKeyFrame(1, 1, visual.Compositor.CreateCubicBezierEasingFunction(
                    new Vector2(0.23f, 1), new Vector2(0.32f, 1)));
                fade.Duration = TimeSpan.FromMilliseconds(150);
                visual.StartAnimation("Opacity", fade);
            }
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
            _editing = true;
            CancelAutoApply();
            ContinuousFanCurve curve = _profile.Curve;
            if (ReferenceEquals(sender, RampUpBox))
                curve.RampUpPercentPerSecond = (int)Math.Round(sender.Value);
            else if (ReferenceEquals(sender, RampDownBox))
                curve.RampDownPercentPerSecond = (int)Math.Round(sender.Value);
            else if (ReferenceEquals(sender, HysteresisBox))
                curve.HysteresisCelsius = (int)Math.Round(sender.Value);
            else
                return;
            RecordCurve();
            ScheduleAutoApply();
        }

        private void ForegroundBindingsBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_loading) return;
            if (ForegroundBindingsBox.FocusState != FocusState.Unfocused) _editing = true;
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
            _editing = true;
            CancelAutoApply();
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
            ErrorText.Visibility = Visibility.Collapsed;
            _applying = true;
            RefreshEditorState();

            try
            {
                _profile.ControlMode = mode;
                _profile.Normalize(_mode);
                // Normalize replaces the arrays. Dragging must still write to this profile.
                SyncChartsFromProfile();
                RefreshPointReadout();
                _drafts[_mode] = _profile.Copy();

                byte operatingMode = _mode;
                FanCurveProfile snapshot = _profile.Copy();
                await FanCurveStorage.SaveAndApplyAsync(ConfigurationService.Instance, operatingMode, snapshot,
                    null, vm.InvalidateForegroundFanBindings, vm.ApplyFanProfileAsync);

                ShellLog.Write("fans",
                    $"controlMode {previous} -> {mode} applied for operating mode {operatingMode}");
                RefreshHints();
            }
            catch (Exception ex)
            {
                _profile.ControlMode = vm.LoadFanProfile(_mode).ControlMode;
                _drafts[_mode] = _profile.Copy();
                SetControlModeSelection(_profile.ControlMode);
                ShellLog.Write("fans",
                    $"controlMode {previous} -> {mode} failed: {ex.Message}");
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

            _editing = true;
            CancelAutoApply();
            _drafts[_mode] = _profile.Copy();
            if (ForegroundBindingsBox is not null)
                _bindingDrafts[_mode] = ForegroundBindingsBox.Text ?? string.Empty;
            _mode = next;
            LoadProfile();
            RefreshHints();
        }

        private void RefreshHints()
        {
            string editing = Loc.T(ProfileManager.ModeToProfileName(_mode));
            EditingHint = _actualMode is not byte actual
                ? LocalizationService.Format("Editing {0} · current mode unavailable", editing)
                : _mode == actual
                ? LocalizationService.Format("Editing: {0} (current mode)", editing)
                : LocalizationService.Format("Editing: {0} — current mode is {1}",
                    editing, Loc.T(ProfileManager.ModeToProfileName(actual)));

            RefreshEditorState();
        }

        private void RefreshEditorState()
        {
            bool editable = IsEditableMode(_selectedControlMode) && !_applying;
            EditorEnabled = editable;
            RefreshHistoryButtons();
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
            CancelAutoApply();

            FanCurveProfile defaults = FanCurveProfile.CreateDefault(_mode);
            defaults.ControlMode = FanControlMode.Curve;
            defaults.Curve.CpuCurve = GHelperFanCurve.Default(_mode);
            defaults.Curve.GpuCurve = GHelperFanCurve.Default(_mode);
            _profile = defaults.Copy();
            _profile.Normalize(_mode);
            RecordCurve();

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

        private async Task ApplyAsync(FanCurveProfile? autoSnapshot = null)
        {
            if (_applying) return;
            CancelAutoApply();
            _editing = true;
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
                SyncChartsFromProfile();
                RefreshPointReadout();

                if (Vm is not { } vm)
                {
                    ShowError(new InvalidOperationException(Loc.T("Fan settings are unavailable: the shell ViewModel is missing.")));
                    return;
                }

                byte mode = _mode;
                FanCurveProfile snapshot = autoSnapshot ?? _profile.Copy();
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

                await FanCurveStorage.SaveAndApplyAsync(ConfigurationService.Instance, mode, snapshot,
                    autoSnapshot is null ? mergedBindings : null,
                    vm.InvalidateForegroundFanBindings, vm.ApplyFanProfileAsync);

                if (autoSnapshot is null) _bindingDrafts.Clear();
                _drafts[mode] = _profile.Copy();
                SetControlModeSelection(_profile.ControlMode);
                RefreshHints();
            }
            catch (Exception ex)
            {
                if (Vm is { } vm)
                {
                    _profile.ControlMode = vm.LoadFanProfile(_mode).ControlMode;
                    _drafts[_mode] = _profile.Copy();
                    SetControlModeSelection(_profile.ControlMode);
                }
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
