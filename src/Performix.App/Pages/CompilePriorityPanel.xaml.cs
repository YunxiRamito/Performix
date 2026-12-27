using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using PreySense.Core.Diagnostics;
using PreySense.Frontend.Services;
using System.Numerics;

namespace Predex.WinUI.Pages;

public sealed partial class CompilePriorityPanel : UserControl
{
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _busy;

    public CompilePriorityPanel()
    {
        InitializeComponent();
        _refresh.Tick += (_, _) => Render();
        Loaded += (_, _) =>
        {
            LocalizationService.LanguageChanged -= OnLanguageChanged;
            LocalizationService.LanguageChanged += OnLanguageChanged;
            OnLanguageChanged(null, EventArgs.Empty);
            FadeIn(this);
        };
        Unloaded += (_, _) =>
        {
            _refresh.Stop();
            LocalizationService.LanguageChanged -= OnLanguageChanged;
        };
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        Bindings.Update();
        Render();
    }

    private async void SessionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || Toolchain.SelectedIndex < 0) return;
        _busy = true;
        SessionButton.IsEnabled = Toolchain.IsEnabled = false;
        var status = CompilePrioritySession.Status;
        var toolchain = Toolchain.SelectedIndex == 1 ? CompileToolchain.Cpp : CompileToolchain.Rust;
        try
        {
            if (status.Running || status.PendingRestore > 0)
                await Task.Run(CompilePrioritySession.Stop);
            else
                await Task.Run(() => CompilePrioritySession.Start(toolchain));
        }
        finally
        {
            _busy = false;
            if (IsLoaded) Render();
        }
    }

    private void Render()
    {
        var s = CompilePrioritySession.Status;
        bool pending = s.PendingRestore > 0;
        SessionButton.IsEnabled = !_busy;
        Toolchain.IsEnabled = !_busy && !s.Running && !pending;
        if (s.Running || pending) Toolchain.SelectedIndex = s.Toolchain == CompileToolchain.Cpp ? 1 : 0;
        SessionButton.Content = pending ? Loc.T("Retry restore") :
            s.Running ? Loc.T("Stop and restore priority") : Loc.T("Lower priority for 10 minutes");
        string summary = pending ? Loc.T("Restoring compiler priority") :
            s.Running ? string.Format(Loc.T("{0} left · {1} workers at lower priority"),
                TimeSpan.FromSeconds(s.RemainingSeconds).ToString(@"mm\:ss"), s.ActiveWorkers)
            : s.Adjusted > 0 ? Loc.T("Session ended") : Loc.T("Off");
        Summary.Text = summary;

        string detail = pending ? string.Format(Loc.T("Could not restore {0} workers. Performix will retry."), s.PendingRestore)
            : s.Running && s.ScanFailed ? Loc.T("Some workers could not be checked or adjusted. Performix will retry.")
            : s.Running && s.ActiveWorkers == 0 ? Loc.T("Waiting for background workers at Normal priority.")
            : !s.Running && s.Adjusted > 0 ? string.Format(Loc.T("Adjusted {0} · restored {1}. Exited or externally changed workers are skipped."), s.Adjusted, s.Restored)
            : Loc.T("Only your Normal priority workers are changed. Stop, expiry or normal app exit restores them.");
        if (Detail.Text != detail)
        {
            Detail.Text = detail;
            FadeIn(Detail);
        }
        if (s.Running || pending) _refresh.Start();
        else _refresh.Stop();
    }

    private static void FadeIn(UIElement element)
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
}
