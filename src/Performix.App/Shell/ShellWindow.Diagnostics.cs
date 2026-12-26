namespace Predex.WinUI
{
    public partial class App
    {
        internal static bool IsMcpServerRunning => _mcpPipeServer?.IsRunning == true;
    }
}

namespace Predex.WinUI.Shell
{
    public sealed partial class ShellWindow
    {
        internal bool? IsKeyboardHookInstalled => _services?.KeyboardHookInstalled;
        internal bool IsSpecialKeyWakeEnabled => _specialKeyWake;
    }
}
