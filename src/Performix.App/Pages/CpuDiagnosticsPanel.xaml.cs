using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using PreySense.Core.Diagnostics;
using PreySense.Frontend.Services;
using WinRT.Interop;
using static PreySense.Frontend.Services.LocalizationService;

namespace Predex.WinUI.Pages;

public sealed record CpuDiagnosticRow(string Label, string Busy, string Clock)
{
    public string Description => Format("{0} · CPU busy {1} · Windows estimate {2}", Label, Busy, Clock);
}

public sealed partial class CpuDiagnosticsPanel : UserControl
{
    private CpuDiagnosticSession? _session;
    private CancellationTokenSource? _sampling;
    private Task _capture = Task.CompletedTask;
    private Task _export = Task.CompletedTask;
    private XamlRoot? _host;
    private CpuDiagnosticSample? _latest;
    private string? _exportMessage;
    private bool _failed;
    private bool _saving;

    public CpuDiagnosticsPanel()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) =>
        {
            if (Visibility != Visibility.Visible) ReleaseSession();
        });
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _host = XamlRoot;
        if (_host != null) _host.Changed += HostChanged;
        LocalizationService.LanguageChanged += RefreshLanguage;
        RefreshLanguage(this, EventArgs.Empty);
        FadeIn(PanelBody);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        LocalizationService.LanguageChanged -= RefreshLanguage;
        if (_host != null) _host.Changed -= HostChanged;
        _host = null;
        ReleaseSession();
    }

    private void HostChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (!sender.IsHostVisible) ReleaseSession();
    }

    private void RefreshLanguage(object? sender, EventArgs e)
    {
        Bindings.Update();
        RefreshState();
        if (_latest is not null) RenderSample(_latest);
    }

    private void ReleaseSession()
    {
        if (_session is not { } session) return;
        _session = null;
        if (App.CurrentShell is { } shell) shell.CpuCaptureActive = false;
        _sampling?.Cancel();
        _sampling = null;
        // Wait for any in-flight read or user-requested save without blocking the UI.
        _ = DisposeAfterAsync(session, _capture, _export);
        _capture = _export = Task.CompletedTask;
        _latest = null;
        _failed = _saving = false;
        _exportMessage = null;
        Details.IsExpanded = false;
        Details.Visibility = Summary.Visibility = Visibility.Collapsed;
        ProcessorRows.ItemsSource = HistoryRows.ItemsSource = null;
        RefreshState();
    }

    private static async Task DisposeAfterAsync(CpuDiagnosticSession session, Task capture, Task export)
    {
        await Task.WhenAll(capture, export).ConfigureAwait(false);
        await Task.Run(session.Dispose).ConfigureAwait(false);
    }

    private void Capture_Click(object sender, RoutedEventArgs e)
    {
        if (_sampling is not null)
        {
            _sampling.Cancel();
            RefreshState();
            return;
        }
        if (_host?.IsHostVisible != true || Visibility != Visibility.Visible) return;
        _failed = false;
        _exportMessage = null;
        try
        {
            _session = _session?.Resume() ?? new CpuDiagnosticSession();
            _sampling = new CancellationTokenSource();
            _capture = CaptureAsync(_session, _sampling);
        }
        catch (Exception)
        {
            _failed = true;
            _sampling?.Dispose();
            _sampling = null;
        }
        RefreshState();
        FadeIn(StateText);
    }

    private async Task CaptureAsync(CpuDiagnosticSession session, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            do
            {
                var sample = await session.SampleAsync(token);
                if (token.IsCancellationRequested || _session != session) break;
                bool first = _latest is null;
                _latest = sample;
                RenderSample(sample);
                if (first)
                {
                    RefreshState();
                    FadeIn(Summary);
                    FadeIn(Details);
                }
            }
            while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            if (_session == session) _failed = true;
        }
        finally
        {
            await Task.Run(session.Dispose);
            cancellation.Dispose();
            if (_session == session)
            {
                _sampling = null;
                RefreshState();
                FadeIn(StateText);
            }
        }
    }

    private void RefreshState()
    {
        CaptureButton.IsEnabled = !_saving && _sampling?.IsCancellationRequested != true;
        if (App.CurrentShell is { } shell) shell.CpuCaptureActive = _sampling != null || _saving;
        CaptureButton.Content = _sampling == null ? Loc.T("Start sampling") : Loc.T("Stop sampling");
        ExportButton.IsEnabled = _latest != null && !_saving;
        StateText.Text = _failed ? Loc.T("Sampling failed. Try again.")
            : _sampling != null ? Loc.T("Sampling every 2 seconds. Auto-hide is paused.")
            : _latest != null ? Loc.T("Sampling stopped. Showing the last reading.")
            : Loc.T("Check CPU load and limits. Closing this page clears the samples.");
        ExportStatus.Text = _exportMessage == null ? "" : Loc.T(_exportMessage);
        ExportStatus.Visibility = _exportMessage == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string Number(double? value, string unit) =>
        value is double n && double.IsFinite(n) ? $"{n:0}{unit}" : Loc.T("Unknown");

    private static string Watts(double? value) =>
        value is double n && double.IsFinite(n) ? $"{n:0.0} W" : Loc.T("Unknown");

    private static string Detected(bool? value) => value switch
    {
        true => Loc.T("Detected"), false => Loc.T("Not detected"), null => Loc.T("Unknown")
    };
    private static string Flag(bool? value) => value switch
    {
        true => Loc.T("Active"),
        false => Loc.T("Inactive"),
        null => Loc.T("Unknown")
    };

    private static (string Name, bool? Active)[] Limits(CpuMsrReading msr) =>
    [
        ("IA EDP / Other", msr.Edp), (Loc.T("Ring EDP"), msr.RingEdp),
        ("PL1", msr.Pl1), ("PL2 / PL3", msr.Pl2), (Loc.T("Thermal"), msr.Thermal),
        ("PROCHOT", msr.Prochot), (Loc.T("Max turbo ratio"), msr.MaxTurbo),
        ("IA VR TDC", msr.VrTdc), ("Ring VR TDC", msr.RingVrTdc),
        (Loc.T("IA VR thermal alert"), msr.VrThermal), (Loc.T("Ring VR thermal alert"), msr.RingVrThermal),
        ("IA RATL", msr.Ratl), (Loc.T("Core current limit"), msr.CurrentLimit),
        (Loc.T("Cross-domain limit"), msr.CrossDomain)
    ];

    private static (string Name, bool? Active)[] HistoricalLimits(CpuMsrReading msr) =>
    [
        (Loc.T("IA EDP / Other history"), msr.EdpLog),
        (Loc.T("Ring EDP history"), msr.RingEdpLog)
    ];

    private void RenderSample(CpuDiagnosticSample sample)
    {
        if (_session == null) return;
        var history = _session.History;
        var limits = Limits(sample.Msr);
        var active = limits.Where(item => item.Active == true).Select(item => item.Name).ToArray();
        Summary.Visibility = Details.Visibility = Visibility.Visible;
        BusyValue.Text = Number(sample.Os.BusyPercent, "%");
        ClockValue.Text = Number(sample.Os.FrequencyMhz, " MHz");
        LimitSummary.Text = active.Length > 0 ? Format("Active indicators · {0}", string.Join(", ", active))
            : limits.All(item => item.Active == false) ? Loc.T("No limit indicators active in this sample.")
            : Loc.T("Limit readings are incomplete or unavailable.");
        PowerWarning.Visibility = sample.PowerSuspect ? Visibility.Visible : Visibility.Collapsed;
        SampleStamp.Text = Format("{0} · {1} of 120 samples retained", sample.Timestamp.ToLocalTime().ToString("HH:mm:ss"), history.Count);
        if (Details.IsExpanded) RenderDetails(sample, history);
    }

    private void Details_Expanding(Expander sender, ExpanderExpandingEventArgs args)
    {
        if (_latest != null && _session != null) RenderDetails(_latest, _session.History);
    }

    private void RenderDetails(CpuDiagnosticSample sample, IReadOnlyList<CpuDiagnosticSample> history)
    {
        var os = sample.Os;
        var msr = sample.Msr;
        ModelText.Text = string.IsNullOrWhiteSpace(os.Model) ? Loc.T("CPU") : os.Model;
        var osLines = new List<string> { Format("Windows utility · {0}", Number(os.UtilityPercent, "%")) };
        if (msr.Activity is { } clocks)
            osLines.Add(Format("Busy clock (APERF/MPERF) · {0}", Number(clocks.BusyMhz, " MHz")));
        if ((msr.Activity?.EffectiveMhz ?? os.EffectiveMhz) is double effective)
            osLines.Add(Format("Effective clock · {0}", Number(effective, " MHz")));
        if ((msr.Activity?.C0Percent ?? os.C0Percent) is double c0)
            osLines.Add(Format("C0 residency · {0}", Number(c0, "%")));
        if (os.MemoryTotalGiB is int gib) osLines.Add(Format("Installed memory · {0} GiB", gib));
        if (os.MemoryModules is int modules) osLines.Add(Format("Memory modules · {0}", modules));
        OsText.Text = string.Join(Environment.NewLine, osLines);
        SourceText.Text = msr.Status switch
        {
            "ok" => Loc.T("MSR readings available"),
            "partial" => Loc.T("Some MSR readings are unavailable."),
            "unsupported" => Loc.T("MSR readings are unsupported on this CPU."),
            "no_driver" => Loc.T("MSR driver unavailable."),
            "access_denied" => Loc.T("MSR access denied."),
            "untrusted" => Loc.T("MSR source could not be verified."),
            _ => Loc.T("MSR readings unavailable.")
        };
        LimitsText.Text = string.Join(Environment.NewLine, Limits(msr).Select(x => $"{x.Name} · {Flag(x.Active)}"));
        LimitsText.Text += Environment.NewLine + string.Join(Environment.NewLine,
            HistoricalLimits(msr).Select(x => $"{x.Name} · {Flag(x.Active)}"));
        if (msr.SampledProcessor is int processor)
            LimitsText.Text += Environment.NewLine + Format("Sampled logical processor · {0}", processor);
        if (msr.VrConfigLocked is bool locked)
            LimitsText.Text += Environment.NewLine + Format("VR configuration lock · {0}", Loc.T(locked ? "Enabled" : "Disabled"));
        var edp = CpuDiagnosticSession.SummarizeEdp(history);
        void AppendRatio(string key, (int Hits, int Measured) value)
        {
            if (value.Measured > 0)
                LimitsText.Text += Environment.NewLine + Format(key, value.Hits, value.Measured);
        }
        AppendRatio("IA EDP at ≥90% CPU busy · {0}/{1} samples", edp.High);
        AppendRatio("IA EDP below 90% CPU busy · {0}/{1} samples", edp.Lower);
        AppendRatio("At ≥90% busy with IA EDP, sampled core current limit · {0}/{1}", edp.CurrentDuringHighEdp);
        PowerText.Text = Format("Package power · {0}", Watts(msr.PackageWatts)) + Environment.NewLine
            + $"PL1 · {Watts(msr.Pl1Watts)}    PL2 · {Watts(msr.Pl2Watts)}";
        RatioText.Text = Format("Turbo ratios by active core count · {0}", msr.TurboRatios.Length == 0
            ? Loc.T("Unknown") : string.Join("  ", msr.TurboRatios.Select((ratio, i) => $"{i + 1}→{ratio}×")));
        HistoryRows.ItemsSource = history.TakeLast(6).Reverse().Select(s => new CpuDiagnosticRow(
            s.Timestamp.ToLocalTime().ToString("HH:mm:ss"), Number(s.Os.BusyPercent, "%"), Number(s.Os.FrequencyMhz, " MHz"))).ToArray();
        int count = Math.Max(os.LogicalMhz.Length, os.LogicalBusyPercent.Length);
        ProcessorCaption.Text = count == 0 ? Loc.T("Logical processor data unavailable.")
            : Loc.T("Processor · Busy · Windows estimate");
        ProcessorRows.ItemsSource = Enumerable.Range(0, count).Select(i => new CpuDiagnosticRow(
            $"CPU {i}", Number(os.LogicalBusyPercent.ElementAtOrDefault(i), "%"),
            Number(os.LogicalMhz.ElementAtOrDefault(i), " MHz"))).ToArray();
        var t = sample.Tuners;
        static string Mv(double? mv) => mv.HasValue ? $"{mv.Value:0.0} mV" : "—";
        static string Pair(double? core, double? cache) => $"{Mv(core)} / {Mv(cache)}";
        var voltage = new List<string>
        {
            Format("HWiNFO at startup · {0}", Pair(sample.Voltage.CoreMv, sample.Voltage.CacheMv)),
            Format("ThrottleStop profile 1 · saved · {0}", Pair(t.SavedCoreMv, t.SavedCacheMv))
        };
        if (sample.Xtu.LogTime is DateTime logged)
            voltage.Add(Format("XTU boot log · {0} · {1}", logged.ToString("yyyy-MM-dd HH:mm"),
                Pair(sample.Xtu.CoreMv, sample.Xtu.CacheMv)));
        if (sample.Xtu.RestrictedThisBoot == true)
            voltage.Add(Loc.T("XTU reported a VBS compatibility restriction on this boot."));
        VoltageText.Text = string.Join(Environment.NewLine, voltage);
        string task = t.TaskFound != true ? Detected(t.TaskFound) : t.TaskEnabled switch
        {
            true => Loc.T("Enabled"), false => Loc.T("Disabled"), null => Loc.T("Unknown")
        };
        TunerText.Text = string.Join(Environment.NewLine,
            Format("ThrottleStop process · {0}", Detected(t.ThrottleStopRunning)),
            Format("ThrottleStop startup task · {0}", task),
            Format("ThrottleStop configuration · {0}", Detected(t.HasConfig)),
            Format("Saved voltage settings · {0}", Detected(t.HasVoltageSettings)),
            Format("Saved power settings · {0}", Detected(t.HasPowerSettings)),
            Format("XTU process · {0}", Detected(t.XtuRunning)),
            Format("Running XTU service · {0}", Detected(t.XtuServiceRunning)));
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_saving || _latest == null || _session is not { } session || App.CurrentShell is not { } shell) return;
        _saving = true;
        _exportMessage = null;
        RefreshState();
        _export = SaveAsync(session, shell);
    }

    private async Task SaveAsync(CpuDiagnosticSession session, Window shell)
    {
        // Publish the task before entering the native dialog's nested message loop.
        await Task.Yield();
        if (_session != session) return;
        string? message = null;
        try
        {
            string? path = ChooseCsv(WindowNative.GetWindowHandle(shell));
            if (_session != session || path == null) return;
            if (!string.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase))
            {
                message = "Choose a file with the .csv extension.";
                return;
            }
            await session.ExportAsync(path, CancellationToken.None);
            message = "CPU samples exported.";
        }
        catch (Exception)
        {
            message = "Could not export samples. Try another location.";
        }
        finally
        {
            if (_session == session)
            {
                _saving = false;
                _exportMessage = message;
                RefreshState();
                if (message != null) FadeIn(ExportStatus);
            }
        }
    }

    // The WinRT picker in this Windows App SDK version cannot run elevated.
    // Keep the dialog owned by the shell and let Windows confirm every overwrite.
    private static unsafe string? ChooseCsv(nint owner)
    {
        const uint overwritePrompt = 0x2, hideReadOnly = 0x4, noChangeDir = 0x8,
            pathMustExist = 0x800, noTestFileCreate = 0x10000, explorer = 0x80000;
        var buffer = new char[32768];
        $"Performix-CPU-{DateTime.Now:yyyyMMdd-HHmmss}.csv".AsSpan().CopyTo(buffer);
        fixed (char* file = buffer, filter = "CSV (*.csv)\0*.csv\0\0", ext = "csv", title = Loc.T("Export CPU samples"))
        {
            var dialog = new OpenFileName
            {
                Size = (uint)sizeof(OpenFileName),
                Owner = owner, Filter = filter, FilterIndex = 1, Title = title,
                File = file, MaxFile = (uint)buffer.Length, DefaultExtension = ext,
                Flags = overwritePrompt | hideReadOnly | noChangeDir | pathMustExist | noTestFileCreate | explorer
            };
            if (GetSaveFileNameW(ref dialog)) return new string(file);
            if (CommDlgExtendedError() != 0) throw new IOException("CSV file dialog failed.");
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct OpenFileName
    {
        public uint Size;
        public nint Owner, Instance;
        public char* Filter, CustomFilter;
        public uint MaxCustomFilter, FilterIndex;
        public char* File;
        public uint MaxFile;
        public char* FileTitle;
        public uint MaxFileTitle;
        public char* InitialDirectory, Title;
        public uint Flags;
        public ushort FileOffset, FileExtension;
        public char* DefaultExtension;
        public nint CustomData, Hook, Template, Reserved;
        public uint ReservedCount, FlagsEx;
    }

    [DllImport("comdlg32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSaveFileNameW(ref OpenFileName dialog);

    [DllImport("comdlg32.dll", ExactSpelling = true)]
    private static extern uint CommDlgExtendedError();

    private static void FadeIn(UIElement element)
    {
        if (Views.ModeOsdWindow.ForceNoMotion || !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0.35f);
        fade.InsertKeyFrame(1, 1, visual.Compositor.CreateCubicBezierEasingFunction(
            new Vector2(0.23f, 1), new Vector2(0.32f, 1)));
        fade.Duration = TimeSpan.FromMilliseconds(160);
        visual.StartAnimation("Opacity", fade);
    }
}
