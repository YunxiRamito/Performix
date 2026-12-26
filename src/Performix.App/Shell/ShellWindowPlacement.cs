using System;

namespace Predex.WinUI.Shell;

// One snapshot for the entire resize. Coordinates are physical desktop pixels,
// including the negative origin of monitors above or to the left of the primary.
internal readonly record struct ShellWindowPlacement(int Left, int Top, int Width, int Height, uint Dpi)
{
    private const int MarginDip = 16;
    internal const int CompactWidthDip = 320;
    internal const int PageMinHeightDip = 200;

    internal int Scale(int dip) => (int)Math.Round(dip * (Dpi == 0 ? 96d : Dpi) / 96d);

    internal ShellBounds Target(int widthDip, int heightDip) =>
        Fit(Scale(widthDip), Scale(heightDip));

    internal ShellBounds Frame(int fromWidth, int fromHeight, ShellBounds target, double progress)
    {
        progress = Math.Clamp(progress, 0, 1);
        int width = (int)Math.Round(fromWidth + (target.Width - fromWidth) * progress);
        int height = (int)Math.Round(fromHeight + (target.Height - fromHeight) * progress);
        return Fit(width, height);
    }

    private ShellBounds Fit(int width, int height)
    {
        int availableWidth = Math.Max(1, Width);
        int availableHeight = Math.Max(1, Height);
        // On a narrow work area, give up the margins before clipping the
        // normal 320 DIP shell or reducing a secondary page below 200 DIP.
        int margin = Scale(MarginDip);
        int marginX = Math.Clamp((availableWidth - Scale(CompactWidthDip)) / 2, 0, margin);
        int marginY = Math.Clamp((availableHeight - Scale(PageMinHeightDip)) / 2, 0, margin);
        width = Math.Clamp(width, 1, availableWidth - 2 * marginX);
        height = Math.Clamp(height, 1, availableHeight - 2 * marginY);
        return new ShellBounds(Left + availableWidth - marginX - width,
            Top + availableHeight - marginY - height, width, height);
    }
}

internal readonly record struct ShellBounds(int X, int Y, int Width, int Height);
