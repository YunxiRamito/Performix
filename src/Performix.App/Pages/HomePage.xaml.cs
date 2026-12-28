using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Predex.WinUI.Services;
using PreySense.Core.Services;
using PreySense.Frontend.ViewModels;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Numerics;

namespace Predex.WinUI.Pages
{
    /// <summary>
    /// Home page: performance-mode row (always) + GPU / display / entry groups (expanded).
    ///
    /// Collapse is a VisualStateManager state on one visual tree — the expanded groups are
    /// never rebuilt, only hidden (UI-DESIGN-RULES §6.2). The window height animation lives
    /// in the shell; this page fades the newly revealed groups in (160 ms, 60 ms delay,
    /// 0/40/80 ms stagger) and fades them out first when collapsing (100 ms).
    /// </summary>
    public sealed partial class HomePage : Page
    {
        private static readonly TimeSpan FadeInDuration = TimeSpan.FromMilliseconds(150);
        private static readonly TimeSpan FadeOutDuration = TimeSpan.FromMilliseconds(100);
        private const int StaggerStepMs = 30;
        private const float SlideOffsetDip = -4f;

        private readonly DispatcherQueue _dispatcher;
        private readonly PropertyChangedSubscription _homeSubscription = new();
        private bool _sectionTranslationReady;
        private bool _collapseInProgress;
        private int _densityAnimId;

        public MainViewModel ViewModel => App.CurrentShell!.ViewModel;

        public HomePage()
        {
            _dispatcher = DispatcherQueue.GetForCurrentThread();
            InitializeComponent();
            // Refresh localized tile labels before OnLoaded assigns any pending-mode tooltip.
            Loc.TrackPage(this, (_, _) => Bindings.Update());
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (App.CurrentShell is not { } shell) return;
            _homeSubscription.Attach(shell.ViewModel, OnViewModelPropertyChanged);
            UpdateModeProgress();
            UpdateGpuTileLayout();

            // Personalisation → Interface: four switches hide four rows of this panel, and four
            // more pick the fields of the status bar itself.
            // Subscribed here (not in the constructor) because the shell drops the whole page
            // tree when the window hides to the tray, so this page is rebuilt and re-reads the
            // persisted flags on every show.
            Predex.WinUI.Services.AppearanceService.UiPanelsChanged -= OnUiPanelsChanged;
            Predex.WinUI.Services.AppearanceService.UiPanelsChanged += OnUiPanelsChanged;
            ApplyInterfacePanels();

            // The status bar reads the shared snapshot directly instead of the ViewModel's
            // CpuFanText / GpuFanText pair: the same snapshot carries the usage and clock fields
            // the row can now show, and MainViewModel only mirrors two of them.
            TelemetryCoordinator.SnapshotAvailable -= OnTelemetrySnapshot;
            TelemetryCoordinator.SnapshotAvailable += OnTelemetrySnapshot;
            RenderStatusBar(TelemetryCoordinator.CurrentSnapshot);

            // --trace evidence for the integration pass: GPU mode state is read on a background
            // task, so "no tile selected" can simply mean "state not known yet / DDS unavailable"
            // rather than a broken binding. Log whatever the ViewModel actually has at load,
            // including the three-mode verdicts and the evidence behind the current reading.
            Predex.WinUI.Services.ShellLog.Write("home",
                $"loaded expanded={_isExpanded} muxMode={ViewModel.ActiveGpuMuxMode} ({ViewModel.GpuMuxModeName}) " +
                $"showDdsTiles={ViewModel.ShowDdsGpuTiles} biosDiscrete={ViewModel.IsBiosDiscreteGpuActive} " +
                $"gpuModes hybrid={ViewModel.IsGpuHybridModeAvailable} " +
                $"integrated={ViewModel.IsGpuIntegratedModeAvailable} " +
                $"discrete={ViewModel.IsGpuDiscreteModeAvailable} " +
                $"current={ViewModel.GpuMuxModeName} basis={ViewModel.GpuModeBasisToken}");
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _densityAnimId++;
            _collapseInProgress = false;
            // Shutdown can clear CurrentShell before XAML unloads the page.
            _homeSubscription.Detach();
            HideModeProgress();
            Predex.WinUI.Services.AppearanceService.UiPanelsChanged -= OnUiPanelsChanged;
            TelemetryCoordinator.SnapshotAvailable -= OnTelemetrySnapshot;
            // Nobody is looking at the status bar any more: stop paying for usage / clock reads.
            TelemetryCoordinator.SetMainWindowExtraMetrics(TelemetryMetrics.None);
        }

        // ── Personalisation → Interface (the four panel switches) ────────────────
        private void OnUiPanelsChanged(object? sender, EventArgs e)
        {
            if (_dispatcher.HasThreadAccess) ApplyInterfacePanels();
            else _dispatcher.TryEnqueue(ApplyInterfacePanels);
        }

        /// <summary>
        /// Shows / hides the four hideable rows. The Settings entry of the widget row is
        /// deliberately not part of WidgetBar: it is the only way into Settings, so hiding it
        /// would strand the user (see Services\UiPanelState.cs).
        /// </summary>
        private void ApplyInterfacePanels()
        {
            bool status = Predex.WinUI.Services.AppearanceService.IsUiPanelVisible(
                Predex.WinUI.Services.UiPanel.StatusBar);
            bool gpu = Predex.WinUI.Services.AppearanceService.IsUiPanelVisible(
                Predex.WinUI.Services.UiPanel.GpuBar);
            bool refreshRate = Predex.WinUI.Services.AppearanceService.IsUiPanelVisible(
                Predex.WinUI.Services.UiPanel.RefreshRateBar);
            bool widgets = Predex.WinUI.Services.AppearanceService.IsUiPanelVisible(
                Predex.WinUI.Services.UiPanel.WidgetBar);

            // All four status-bar fields off means the row would print two bare device labels:
            // an empty row is not worth 18 DIP (UI-DESIGN-RULES §5), so it leaves with them.
            bool statusFields = Predex.WinUI.Services.AppearanceService.UiPanels.AnyStatusFieldVisible;

            SetRowVisible(StatusSection, status && statusFields);
            SetRowVisible(GpuSection, gpu);
            SetRowVisible(DisplaySection, refreshRate);

            SetRowVisible(EntryLighting, widgets);
            SetRowVisible(EntryOverlay, widgets);
            SetRowVisible(EntryFans, widgets);
            SetRowVisible(EntryTuning, widgets);

            if (widgets)
            {
                Grid.SetColumn(EntrySettings, 4);
                Grid.SetColumnSpan(EntrySettings, 1);
                EntrySettings.Height = 38;
                EntrySettingsContent.Orientation = Orientation.Vertical;
                EntrySettingsContent.Spacing = 2;
            }
            else
            {
                Grid.SetColumn(EntrySettings, 0);
                Grid.SetColumnSpan(EntrySettings, 5);
                EntrySettings.Height = 30;
                EntrySettingsContent.Orientation = Orientation.Horizontal;
                EntrySettingsContent.Spacing = 6;
            }

            ApplyStatusBarDemand();
            RenderStatusBar(TelemetryCoordinator.CurrentSnapshot);

            Predex.WinUI.Services.ShellLog.Write("home",
                $"interface panels statusBar={status} gpuBar={gpu} refreshRateBar={refreshRate} widgetBar={widgets} " +
                $"statusFields={DescribeStatusFields()}");
        }

        /// <summary>Which status-bar fields are on, as log text (one line per panel rebuild).</summary>
        private static string DescribeStatusFields()
        {
            var panels = Predex.WinUI.Services.AppearanceService.UiPanels;
            return $"temp={panels.StatusBarTemperature} usage={panels.StatusBarUsage} " +
                   $"freq={panels.StatusBarFrequency} fan={panels.StatusBarFan}";
        }

        private static void SetRowVisible(FrameworkElement row, bool visible)
            => row.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

        // ── Status bar: which fields, and how they are rendered ──────────────────
        //
        // One 14 DIP line, CPU left / GPU right, each column a label plus a star-sized value that
        // trims. The compact forms (62°, 41%, 4.2G, 4109) are what makes four fields fit one
        // column of a 320 DIP window; the exact reading, units included, is the tooltip. A field
        // with no reading prints "—" — never a blank, and never an invented number.
        private readonly record struct StatusField(string Compact, string Exact);

        /// <summary>Asks the coordinator for the sensors the current selection actually shows.</summary>
        private void ApplyStatusBarDemand()
        {
            var panels = Predex.WinUI.Services.AppearanceService.UiPanels;
            TelemetryMetrics extra = TelemetryMetrics.None;

            if (panels.StatusBarUsage)
                extra |= TelemetryMetrics.CpuUsage | TelemetryMetrics.GpuUsage;
            if (panels.StatusBarFrequency)
                extra |= TelemetryMetrics.CpuClock | TelemetryMetrics.GpuActiveClock;

            TelemetryCoordinator.SetMainWindowExtraMetrics(extra);
        }

        private void OnTelemetrySnapshot(TelemetrySnapshot snapshot)
        {
            // SnapshotAvailable is raised on the sampling thread.
            _dispatcher.TryEnqueue(() => RenderStatusBar(snapshot));
        }

        private void RenderStatusBar(TelemetrySnapshot snapshot)
        {
            var panels = Predex.WinUI.Services.AppearanceService.UiPanels;
            if (TxtStatusCpu is null || TxtStatusGpu is null) return;

            List<StatusField> cpu = BuildFields(snapshot, gpu: false, panels);
            List<StatusField> gpu = BuildFields(snapshot, gpu: true, panels);

            SetStatusText(TxtStatusCpu, cpu);
            SetStatusText(TxtStatusGpu, gpu);
        }

        private static void SetStatusText(TextBlock target, List<StatusField> fields)
        {
            string compact = string.Empty;
            string exact = string.Empty;
            foreach (StatusField field in fields)
            {
                compact = compact.Length == 0 ? field.Compact : compact + " " + field.Compact;
                exact = exact.Length == 0 ? field.Exact : exact + " · " + field.Exact;
            }

            target.Text = compact.Length == 0 ? "—" : compact;
            // The compact form ("62° 41% 4.2G 4109") is not self-describing, so the exact reading
            // with units is both the tooltip and the screen-reader value (UI-DESIGN-RULES §7.4 —
            // the accessible text may be longer than the visible text, it just must not be drawn).
            ToolTipService.SetToolTip(target, exact.Length == 0 ? null : exact);
            AutomationProperties.SetHelpText(target, exact);
        }

        private static List<StatusField> BuildFields(
            TelemetrySnapshot snapshot, bool gpu, UiPanelVisibility panels)
        {
            var fields = new List<StatusField>(4);
            if (panels.StatusBarTemperature) fields.Add(Temperature(snapshot, gpu));
            if (panels.StatusBarUsage) fields.Add(Usage(snapshot, gpu));
            if (panels.StatusBarFrequency) fields.Add(Frequency(snapshot, gpu));
            if (panels.StatusBarFan) fields.Add(Fan(snapshot, gpu));
            return fields;
        }

        // The three readings below are only trusted while the snapshot is valid, exactly like
        // MainViewModel.ApplyMainWindowTelemetry: a stale snapshot reports nulls, and a null must
        // render as "—" rather than as a zero.
        private static StatusField Temperature(TelemetrySnapshot snapshot, bool gpu)
        {
            int? celsius = snapshot.IsValid ? (gpu ? snapshot.GpuTemp : snapshot.CpuTemp) : null;
            return celsius is > 0
                ? new StatusField($"{celsius}°", $"{celsius} °C")
                : new StatusField("—", "—");
        }

        private static StatusField Usage(TelemetrySnapshot snapshot, bool gpu)
        {
            int? percent = snapshot.IsValid ? (gpu ? snapshot.GpuUsage : snapshot.CpuUsage) : null;
            return percent is >= 0 and <= 100
                ? new StatusField($"{percent}%", $"{percent} %")
                : new StatusField("—", "—");
        }

        private static StatusField Frequency(TelemetrySnapshot snapshot, bool gpu)
        {
            // CPU: the P-core active clock (CpuActiveFrequencyMhz is the same sample's maximum).
            // GPU: NVAPI's active clock, falling back to the reported clock.
            int? mhz = snapshot.IsValid
                ? (gpu
                    ? snapshot.GpuActiveClockMhz ?? snapshot.GpuClockMhz
                    : snapshot.CpuClockMhz ?? snapshot.CpuActiveFrequencyMhz)
                : null;

            if (mhz is not > 0) return new StatusField("—", "—");

            string compact = mhz >= 1000
                ? (mhz.Value / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + "G"
                : mhz.Value.ToString(CultureInfo.InvariantCulture) + "M";
            return new StatusField(compact, $"{mhz} MHz");
        }

        private static StatusField Fan(TelemetrySnapshot snapshot, bool gpu)
        {
            int? rpm = snapshot.IsValid ? (gpu ? snapshot.GpuRpm : snapshot.CpuRpm) : null;
            return rpm is > 0
                ? new StatusField($"{rpm}", $"{rpm} RPM")
                : new StatusField("—", "—");
        }

        // ── Density state ────────────────────────────────────────────────────────
        public bool IsExpanded => _isExpanded;
        private bool _isExpanded;

        /// <summary>Switches the density state without any animation.</summary>
        public void SetExpandedState(bool expanded)
        {
            _densityAnimId++;
            _collapseInProgress = false;
            _isExpanded = expanded;
            VisualStateManager.GoToState(this, expanded ? "Expanded" : "Collapsed", false);
            ResetSectionVisuals();
        }

        /// <summary>
        /// Collapsed → expanded: reveal all visible sections and stagger them in with
        /// Opacity + Translation.Y (0 / 30 / 60 / 90 ms, 150 ms each, 240 ms total).
        /// </summary>
        public void PlayExpandContent()
        {
            int animId = ++_densityAnimId;
            bool interruptedCollapse = _collapseInProgress;
            _collapseInProgress = false;
            _isExpanded = true;

            EnsureSectionTranslation();
            List<UIElement> sections = VisibleSections();

            if (!MotionEnabled() || sections.Count == 0)
            {
                VisualStateManager.GoToState(this, "Expanded", false);
                ResetSectionVisuals();
                return;
            }

            if (!interruptedCollapse)
            {
                foreach (UIElement section in sections)
                {
                    Visual v = ElementCompositionPreview.GetElementVisual(section);
                    v.Opacity = 0f;
                    v.Properties.InsertVector3("Translation", new Vector3(0f, SlideOffsetDip, 0f));
                }
            }

            VisualStateManager.GoToState(this, "Expanded", false);

            for (int i = 0; i < sections.Count; i++)
            {
                Visual visual = ElementCompositionPreview.GetElementVisual(sections[i]);
                Compositor compositor = visual.Compositor;
                var ease = compositor.CreateCubicBezierEasingFunction(
                    new Vector2(0.23f, 1f), new Vector2(0.32f, 1f));

                TimeSpan delay = interruptedCollapse
                    ? TimeSpan.Zero
                    : TimeSpan.FromMilliseconds(i * StaggerStepMs);

                // Translation (not Offset): composes additively with StackPanel layout so the
                // sections stay in flow. When interrupting a collapse, omit keyframe 0 so the
                // compositor smoothly reverses from the live in-flight opacity & position.
                var fade = compositor.CreateScalarKeyFrameAnimation();
                if (!interruptedCollapse) fade.InsertKeyFrame(0f, 0f);
                fade.InsertKeyFrame(1f, 1f, ease);
                fade.Duration = FadeInDuration;
                fade.DelayTime = delay;

                var slide = compositor.CreateVector3KeyFrameAnimation();
                if (!interruptedCollapse) slide.InsertKeyFrame(0f, new Vector3(0f, SlideOffsetDip, 0f));
                slide.InsertKeyFrame(1f, Vector3.Zero, ease);
                slide.Duration = FadeInDuration;
                slide.DelayTime = delay;

                visual.StartAnimation("Opacity", fade);
                visual.StartAnimation("Translation", slide);
            }
        }

        /// <summary>Expanded → collapsed: all visible sections leave together (100 ms), then the shell shrinks.</summary>
        public void PlayCollapseContent(Action? onComplete = null)
        {
            int animId = ++_densityAnimId;
            _isExpanded = false;
            EnsureSectionTranslation();
            List<UIElement> sections = VisibleSections();

            if (!MotionEnabled() || sections.Count == 0)
            {
                _collapseInProgress = false;
                VisualStateManager.GoToState(this, "Collapsed", false);
                ResetSectionVisuals();
                onComplete?.Invoke();
                return;
            }

            _collapseInProgress = true;
            int pending = sections.Count;
            foreach (UIElement section in sections)
            {
                Visual visual = ElementCompositionPreview.GetElementVisual(section);
                Compositor compositor = visual.Compositor;
                var ease = compositor.CreateCubicBezierEasingFunction(
                    new Vector2(0.23f, 1f), new Vector2(0.32f, 1f));

                // Omit keyframe 0 so interrupting an expand fades down from the live value.
                var fade = compositor.CreateScalarKeyFrameAnimation();
                fade.InsertKeyFrame(1f, 0f, ease);
                fade.Duration = FadeOutDuration;

                var slide = compositor.CreateVector3KeyFrameAnimation();
                slide.InsertKeyFrame(1f, new Vector3(0f, SlideOffsetDip, 0f), ease);
                slide.Duration = FadeOutDuration;

                var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
                visual.StartAnimation("Opacity", fade);
                visual.StartAnimation("Translation", slide);
                batch.End();
                batch.Completed += (_, _) =>
                {
                    if (--pending > 0) return;
                    if (animId != _densityAnimId) return;
                    _collapseInProgress = false;
                    VisualStateManager.GoToState(this, "Collapsed", false);
                    ResetSectionVisuals();
                    onComplete?.Invoke();
                };
            }
        }

        private void EnsureSectionTranslation()
        {
            if (_sectionTranslationReady) return;
            _sectionTranslationReady = true;
            foreach (UIElement section in AllSections())
                ElementCompositionPreview.SetIsTranslationEnabled(section, true);
        }

        private void ResetSectionVisuals()
        {
            EnsureSectionTranslation();
            foreach (UIElement section in AllSections())
            {
                Visual visual = ElementCompositionPreview.GetElementVisual(section);
                visual.Opacity = 1f;
                visual.Properties.InsertVector3("Translation", Vector3.Zero);
            }
        }

        private UIElement[] AllSections() => [StatusSection, GpuSection, DisplaySection, EntrySection];

        private List<UIElement> VisibleSections()
        {
            var visible = new List<UIElement>(4);
            foreach (UIElement section in AllSections())
            {
                if (section.Visibility == Visibility.Visible)
                    visible.Add(section);
            }
            return visible;
        }

        private static bool MotionEnabled()
        {
            try { return new Windows.UI.ViewManagement.UISettings().AnimationsEnabled; }
            catch { return true; }
        }

        private Button? _pendingTile;
        private int _modeProgressRevision;

        private void UpdateModeProgress()
        {
            if (!IsLoaded) return;
            Button? next = null;
            if (ViewModel.PendingPowerMode is byte mode)
            {
                foreach (var child in ModeTiles.Children)
                {
                    if (child is Button tile && tile.CommandParameter is string parameter &&
                        byte.TryParse(parameter, out byte target) && target == mode)
                    {
                        next = tile;
                        break;
                    }
                }
            }
            if (next == _pendingTile) return;
            RestoreModeTooltip();
            int revision = ++_modeProgressRevision;
            _pendingTile = next;
            if (next != null)
            {
                string status = Loc.T("Switching power mode…");
                AutomationProperties.SetItemStatus(next, status);
                ToolTipService.SetToolTip(next, status);
                Grid.SetColumn(ModeSwitchProgress, Grid.GetColumn(next));
                ModeSwitchProgress.Visibility = Visibility.Visible;
                ModeSwitchProgress.IsIndeterminate = true;
            }

            var visual = ElementCompositionPreview.GetElementVisual(ModeSwitchProgress);
            if (!MotionEnabled())
            {
                visual.Opacity = 1;
                if (next == null) HideModeProgress();
                return;
            }
            var compositor = visual.Compositor;
            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, next == null ? 1f : 0f);
            fade.InsertKeyFrame(1f, next == null ? 0f : 1f,
                compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f)));
            fade.Duration = next == null ? FadeOutDuration : FadeInDuration;
            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            visual.StartAnimation("Opacity", fade);
            batch.Completed += (_, _) =>
            {
                if (revision == _modeProgressRevision && next == null) HideModeProgress();
            };
            batch.End();
        }

        private void RestoreModeTooltip()
        {
            if (_pendingTile == null) return;
            AutomationProperties.SetItemStatus(_pendingTile, string.Empty);
            ToolTipService.SetToolTip(_pendingTile, AutomationProperties.GetName(_pendingTile));
            _pendingTile = null;
        }

        private void HideModeProgress()
        {
            _modeProgressRevision++;
            RestoreModeTooltip();
            ModeSwitchProgress.IsIndeterminate = false;
            ModeSwitchProgress.Visibility = Visibility.Collapsed;
        }

        // ── GPU tiles ────────────────────────────────────────────────────────────
        private bool _telemetryLogged;

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_dispatcher.HasThreadAccess && (!_homeSubscription.IsAttached || App.CurrentShell == null)) return;
            if (e.PropertyName == nameof(MainViewModel.PendingPowerMode))
            {
                if (_dispatcher.HasThreadAccess) UpdateModeProgress();
                else _dispatcher.TryEnqueue(() =>
                {
                    if (_homeSubscription.IsAttached && App.CurrentShell != null) UpdateModeProgress();
                });
                return;
            }
            // The GPU row is a fixed three-column layout, so no property drives a re-flow here:
            // each tile's IsEnabled / tooltip / selected state comes straight from x:Bind.

            // One line of evidence per run: prove CPU and GPU fan come from separate properties
            // (a review flagged "both 4109 RPM" as a possible double binding).
            if (_telemetryLogged || e.PropertyName != nameof(MainViewModel.CpuFanText)) return;

            if (_dispatcher.HasThreadAccess) LogTelemetryOnce();
            else _dispatcher.TryEnqueue(() =>
            {
                if (_homeSubscription.IsAttached && App.CurrentShell != null) LogTelemetryOnce();
            });
        }

        private void LogTelemetryOnce()
        {
            if (_telemetryLogged) return;
            _telemetryLogged = true;
            Predex.WinUI.Services.ShellLog.Write("home",
                $"telemetry cpu={ViewModel.CpuTemperatureText}/{ViewModel.CpuFanText} " +
                $"gpu={ViewModel.GpuTemperatureText}/{ViewModel.GpuFanText} " +
                $"display={ViewModel.ActiveGpuDisplayMode} muxMode={ViewModel.ActiveGpuMuxMode}");
        }

        /// <summary>
        /// The GPU row is a fixed three-column layout: one tile per mode, and a mode this machine
        /// cannot do is disabled in place (greyed + reason in its tooltip), never hidden. There is
        /// nothing left to re-flow, so this re-asserts the placement and records the capability
        /// set once per load — the log line is what tells "this chassis cannot do it" apart from
        /// "the binding broke".
        /// </summary>
        private void UpdateGpuTileLayout()
        {
            Grid.SetColumn(GpuHybridTile, 0);
            Grid.SetColumn(GpuIntegratedTile, 1);
            Grid.SetColumn(GpuDiscreteTile, 2);

            Predex.WinUI.Services.ShellLog.Write("home",
                $"gpu tiles columns=3 " +
                $"hybrid={Describe(ViewModel.GpuCapabilities.Hybrid)} " +
                $"integrated={Describe(ViewModel.GpuCapabilities.Integrated)} " +
                $"discrete={Describe(ViewModel.GpuCapabilities.Discrete)}");
        }

        /// <summary>One tile's verdict as log text: available, or which blocker disabled it.</summary>
        private static string Describe(PreySense.Gpu.GpuModeAvailability availability) =>
            availability.IsAvailable ? "on" : $"off({availability.Blocker})";

        // ── Entry points into the other pages ────────────────────────────────────
        private void LightingShortcut_Click(object sender, RoutedEventArgs e)
            => App.CurrentShell?.NavigateTo("Lighting");

        private void OverlayShortcut_Click(object sender, RoutedEventArgs e)
            => App.CurrentShell?.NavigateTo("Overlay");

        private void FansShortcut_Click(object sender, RoutedEventArgs e)
            => App.CurrentShell?.NavigateTo("Fans");

        private void TuningShortcut_Click(object sender, RoutedEventArgs e)
            => App.CurrentShell?.NavigateTo("Tuning");

        private void SettingsShortcut_Click(object sender, RoutedEventArgs e)
            => App.CurrentShell?.NavigateTo("Settings");
    }
}
