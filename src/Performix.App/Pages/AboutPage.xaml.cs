// About — settings sub-page code-behind (split out of "Updates and About").
//
// The diagnostic snapshot reads only existing runtime state and local OS metadata.
// It never starts hardware discovery, requests telemetry or copies logs.
//
// The repository URL is a display fact, not a configuration value: it is the same project the
// installer's User-Agent names (src\Performix.Installer\Program.cs), and the update feed is a
// separate, publisher-controlled concern that lives in Services\Update.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Imaging;
using Predex.WinUI.Services;
using PreySense.Core.Services;
using PreySense.Frontend.Services;
using PreySense.Frontend.ViewModels;
using PreySense.Mode;
using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;

namespace Predex.WinUI.Pages
{
    public sealed partial class AboutPage : Page, IPredexPage
    {
        /// <summary>The project page shown in the Repository row.</summary>
        private const string ProjectUrl = "https://github.com/YunxiRamito/Performix";

        public AboutPage()
        {
            InitializeComponent();
            Loc.TrackPage(this, OnLanguageChanged);
        }

        private MainViewModel? _vm;

        /// <summary>Shell page contract (SHELL-CONTRACT §3).</summary>
        public MainViewModel? Vm
        {
            get => _vm;
            set
            {
                _vm = value;
                if (_vm is null)
                {
                    try { Bindings.StopTracking(); } catch { }
                }
            }
        }

        // ── Facts (re-read by Bindings.Update() after a language switch) ─────────
        public string VersionText => AboutInfo.VersionText;

        public string BuildTimeText => AboutInfo.BuildTimeText;

        /// <summary>
        /// "X64" when the process and the OS agree, "X86 · X64" only when the process is
        /// emulated. Printing the same architecture twice carried no information.
        /// </summary>
        public string ArchitectureText
        {
            get
            {
                Architecture process = RuntimeInformation.ProcessArchitecture;
                Architecture os = RuntimeInformation.OSArchitecture;
                return process == os ? os.ToString() : $"{process} · {os}";
            }
        }

        public string RepositoryUrl => ProjectUrl;

        /// <summary>The link label: the host + path without the scheme, so it fits the column.</summary>
        public string RepositoryLabel => ProjectUrl.Replace("https://", string.Empty, StringComparison.Ordinal);

        public string LogsFolderPath => AboutInfo.LogsFolderPath;

        // ── Lifetime ─────────────────────────────────────────────────────────────
        private void AppIcon_ImageFailed(object sender, ExceptionRoutedEventArgs e)
        {
            // The unpackaged build also ships a PNG mark for hosts without an ICO codec.
            if (sender is not Image image) return;
            image.ImageFailed -= AppIcon_ImageFailed;
            image.Source = new BitmapImage(new Uri("ms-appx:///Assets/performix-mark.png"));
        }

        private bool _showDiagnosticActions;

        private void Diagnostics_Expanding(Expander sender, ExpanderExpandingEventArgs args)
        {
            _showDiagnosticActions = true;
            RefreshDiagnostics();
        }

        private void Diagnostics_Collapsed(Expander sender, ExpanderCollapsedEventArgs args)
        {
            _showDiagnosticActions = false;
            DiagnosticStatus.Text = Loc.T("View and copy device and app status.");
        }

        private void Diagnostics_SizeChanged(object sender, SizeChangedEventArgs args)
        {
            if (!IsLoaded || args.PreviousSize.Height == 0 || args.NewSize.Height == args.PreviousSize.Height) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!IsLoaded) return;
                App.CurrentShell?.RefitCurrentPageHeight();
                // Long model names or translated labels can add lines. Scroll only on expansion.
                if (!_showDiagnosticActions || !DiagnosticsPanel.IsExpanded) return;
                _showDiagnosticActions = false;
                DiagnosticActions.StartBringIntoView();
            });
        }

        private void OnLanguageChanged(object? sender, EventArgs e)
        {
            Bindings.Update();
            if (DiagnosticsPanel.IsExpanded) RefreshDiagnostics();
        }

        private string _snapshotTime = string.Empty;

        private static string ModelName()
        {
            // Windows caches the SMBIOS product label here. Never include system name,
            // account, serial number, file paths or raw driver/diagnostic messages.
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
                if (key?.GetValue("SystemProductName", null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames)
                    is string raw && raw.Trim() is { Length: > 0 and <= 80 } model &&
                    model.All(c => char.IsLetterOrDigit(c) || " ._-()+".Contains(c)))
                    return model;
            }
            catch (Exception) { /* A restricted account may not have registry access. */ }
            return Loc.T("Unknown");
        }

        private string FanProfileText()
        {
            if (Vm?.ReadFanDiagnostics() is not { } fan || !ProfileManager.IsSupportedMode(fan.Profile))
                return Loc.T("Unknown");
            string source = Loc.T(fan.Bound ? "App binding" : "Power mode");
            string control = Loc.T(fan.Paused ? "Paused" : fan.Control.ToString());
            return $"{Loc.T(ProfileManager.ModeToProfileName(fan.Profile))} / {control} ({source})";
        }

        private void RefreshDiagnostics()
        {
            var shell = App.CurrentShell;
            var sample = TelemetryCoordinator.CurrentSnapshot;
            var now = DateTimeOffset.Now;
            long tick = Stopwatch.GetTimestamp();
            long last = sample.EffectiveThermalTicks;
            string sampleTime = sample.IsValid && last > 0 && last <= tick &&
                                (sample.CpuTemp > 0 || sample.GpuTemp > 0)
                ? (now - Stopwatch.GetElapsedTime(last, tick)).ToString("G")
                : Loc.T("Unknown");
            string hook = shell?.IsKeyboardHookInstalled switch
            {
                true => Loc.T("Installed"),
                false => Loc.T("Not installed"),
                null => Loc.T("Unknown")
            };
            string wake = shell is null ? Loc.T("Unknown") : Loc.T(shell.IsSpecialKeyWakeEnabled ? "On" : "Off");
            string gpu = Loc.T(Vm?.IsGpuClockTuningAvailable == true ? "Supported" : "Unconfirmed");
            string mcp = Loc.T(App.IsMcpServerRunning ? "Running" : "Stopped");
            _snapshotTime = LocalizationService.Format("Snapshot at {0}", now.ToString("G"));
            DiagnosticDetails.Text = string.Join(Environment.NewLine,
                $"{Loc.T("Model")} · {ModelName()}",
                $"Windows · {Environment.OSVersion.Version} ({ArchitectureText})",
                $"{Loc.T("Last sensor sample")} · {sampleTime}",
                $"{Loc.T("Fan profile")} · {FanProfileText()}",
                $"{Loc.T("GPU clock offsets")} · {gpu}",
                $"{Loc.T("Keyboard hook")} · {hook}",
                $"{Loc.T("Special Key Wake")} · {wake}",
                $"{Loc.T("MCP server")} · {mcp}");
            DiagnosticStatus.Text = _snapshotTime;
        }

        private static void FadeChange(UIElement element)
        {
            if (!new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) return;
            var visual = ElementCompositionPreview.GetElementVisual(element);
            var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0, 0.45f);
            fade.InsertKeyFrame(1, 1, visual.Compositor.CreateCubicBezierEasingFunction(
                new Vector2(0.23f, 1), new Vector2(0.32f, 1)));
            fade.Duration = TimeSpan.FromMilliseconds(150);
            visual.StartAnimation("Opacity", fade);
        }

        private void RefreshDiagnostics_Click(object sender, RoutedEventArgs e)
        {
            RefreshDiagnostics();
            FadeChange(DiagnosticDetails);
            FadeChange(DiagnosticStatus);
        }

        private void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
        {
            // Copy the exact snapshot the user reviewed, even if the live state changed.
            try
            {
                var package = new DataPackage();
                package.SetText(string.Join(Environment.NewLine, $"Performix {VersionText}", _snapshotTime, DiagnosticDetails.Text));
                Clipboard.SetContent(package);
                DiagnosticStatus.Text = Loc.T("Diagnostics copied");
            }
            catch (Exception) { DiagnosticStatus.Text = Loc.T("Could not copy diagnostics"); }
            FadeChange(DiagnosticStatus);
        }

        // ── Actions ──────────────────────────────────────────────────────────────
        private void OpenLogsFolder_Click(object sender, RoutedEventArgs e)
        {
            string hint = AboutInfo.OpenLogsFolder()
                ? Loc.T("Find activity in shell.log and crash reports in crash.log.")
                : Loc.T("Could not open the logs folder. Check your access to this folder.");
            if (LogsHint.Text == hint) return;
            LogsHint.Text = hint;
            FadeChange(LogsHint);
            App.CurrentShell?.RefitCurrentPageHeight();
        }
    }
}
