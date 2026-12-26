using Predex.WinUI.Shell;

namespace PreySense.Tests;

[TestClass]
public class ShellWindowPlacementTests
{
    [TestMethod]
    [DataRow(96, 320, 920, 16)]
    [DataRow(120, 400, 1150, 20)]
    [DataRow(144, 480, 1380, 24)]
    [DataRow(192, 640, 1840, 32)]
    [DataRow(0, 320, 920, 16)]
    public void ExpandAndCollapse_KeepDesktopAnchorAcrossScales(
        int dpi, int homeWidth, int editorWidth, int margin)
    {
        // Left display above the primary, with additional top and left insets.
        var display = new ShellWindowPlacement(-2500, -1400, 2500, 1360, (uint)dpi);
        ShellBounds home = display.Target(320, 116);
        ShellBounds editor = display.Target(920, 580);
        Assert.AreEqual(homeWidth, home.Width);
        Assert.AreEqual(editorWidth, editor.Width);
        foreach (var (start, end) in new[] { (home, editor), (editor, home) })
        {
            Assert.AreEqual(start, display.Frame(start.Width, start.Height, end, 0));
            for (int tick = 0; tick <= 16; tick++)
            {
                var frame = display.Frame(start.Width, start.Height, end, tick / 16d);
                Assert.AreEqual(-margin, frame.X + frame.Width);
                Assert.AreEqual(-40 - margin, frame.Y + frame.Height);
            }
            Assert.AreEqual(end, display.Frame(start.Width, start.Height, end, 1));
        }
    }

    [TestMethod]
    public void SmallerMonitor_ClampsEveryFrameEvenWhenTheOldWindowIsTooBig()
    {
        var display = new ShellWindowPlacement(1920, 40, 800, 600, 192);
        var target = display.Target(320, 116);
        Assert.AreEqual(new ShellBounds(1952, 72, 736, 536), display.Target(920, 580));
        foreach (double progress in new[] { 0, 0.2, 0.5, 0.9, 1 })
        {
            var frame = display.Frame(1840, 1160, target, progress);
            Assert.IsTrue(frame.X >= 1952 && frame.Y >= 72);
            Assert.AreEqual(2688, frame.X + frame.Width);
            Assert.AreEqual(608, frame.Y + frame.Height);
        }
        Assert.AreEqual(target, display.Frame(1840, 1160, target, 1));
    }

    [TestMethod]
    public void TinyWorkArea_ReducesMarginsBeforeClippingThePage()
    {
        var narrow = new ShellWindowPlacement(60, 20, 648, 416, 192);
        Assert.AreEqual(new ShellBounds(64, 28, 640, 400), narrow.Target(320, 200));
        var smaller = new ShellWindowPlacement(-500, 12, 500, 260, 192);
        Assert.AreEqual(new ShellBounds(-500, 12, 500, 260), smaller.Target(920, 580));
    }
}
