using System;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

namespace Predex.WinUI.Pages;

internal static class PanelTransitions
{
    // Shared, interruptible entrance and exit for mutually exclusive panels.
    internal static void Attach(params UIElement[] panels)
    {
        if (panels.Length == 0 || Views.ModeOsdWindow.ForceNoMotion ||
            !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) return;

        var compositor = ElementCompositionPreview.GetElementVisual(panels[0]).Compositor;
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0), new Vector2(0, 1));
        var enter = compositor.CreateScalarKeyFrameAnimation();
        enter.Target = "Opacity";
        enter.InsertKeyFrame(0, 0);
        enter.InsertKeyFrame(1, 1, ease);
        enter.Duration = TimeSpan.FromMilliseconds(170);
        var exit = compositor.CreateScalarKeyFrameAnimation();
        exit.Target = "Opacity";
        exit.InsertKeyFrame(1, 0, ease);
        exit.Duration = TimeSpan.FromMilliseconds(90);
        foreach (var panel in panels)
        {
            ElementCompositionPreview.SetImplicitShowAnimation(panel, enter);
            ElementCompositionPreview.SetImplicitHideAnimation(panel, exit);
        }
    }
}
