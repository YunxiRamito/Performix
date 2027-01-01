using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Predex.WinUI.Services;

// A search hit only names a destination. It cannot execute a command, change a mode,
// or read a device. The same page metadata feeds both the directory and the search.
internal sealed record SettingsLink(
    string Page, string TitleKey, string? Target = null, string? Section = null, string Keywords = "");

internal sealed class SettingsCatalog
{
    private static readonly SettingsLink[] Destinations =
    [
        new("Power", "Power and battery"),
        new("Tuning", "Tuning", Keywords: "性能调校 performance tuning"),
        new("Services", "Services", Keywords: "OEM PSSvc 厂商服务 后台服务"),
        new("General", "General"),
        new("Personalize", "Personalisation", Keywords: "personalization"),
        new("Update", "Update", Keywords: "版本更新 检查更新 下载 download"),
        new("About", "About", Keywords: "版本 信息 GitHub license version"),
        new("Fans", "Fans", Keywords: "风扇曲线 转速 散热 fan curve rpm"),
        new("Lighting", "Lighting", Keywords: "RGB 键盘背光 键盘灯 光效 keyboard backlight"),
        new("Overlay", "Overlay", Keywords: "OSD HUD 游戏浮窗 屏幕显示"),

        new("Power", "Windows power plans", "ExpPowerPlans",
            Keywords: "电源方案 电源计划 卓越性能 高性能 平衡 节能 最小处理器状态 100% Ultimate High Performance power scheme"),
        new("Power", "Plugged in", "CmbAcPowerMode", Keywords: "交流电源 插电 接通电源 电源模式 AC plugged in"),
        new("Power", "On battery", "CmbBatteryPowerMode", Keywords: "使用电池时 电池模式 拔电 断电 DC unplugged on battery power"),
        new("Power", "Windows energy saver", "ChkEnergySaverOnBattery", Keywords: "省电 节电 节能 battery saver"),
        new("Power", "Limit charging to 80%", "ChkBatteryLimit", Keywords: "充电上限 电池限充 充电保护 电池保护 battery limit 80%"),
        new("Power", "USB charging while off", "CmbUsbCharging", Keywords: "关机充电 USB供电 power off charging"),

        new("General", "Language", "CmbLanguage", Keywords: "界面语言 中文 简体中文 English 语言切换"),
        new("General", "Run on Startup", "ChkRunOnStartup", Keywords: "登录 开机自启 自启动 随系统启动 autostart tray"),
        new("General", "Keep panel on top", "ChkAlwaysOnTop", Keywords: "窗口置顶 自动隐藏 always on top pin"),
        new("General", "Predator key", "ChkSpecialKeyWake", Keywords: "快捷键 热键 特殊键唤醒 猛兽键 hotkey wake PredatorSense"),
        new("General", "Local AI control (MCP)", "ChkMcpBridge", Keywords: "Codex MCP服务 智能助手 接口 桥接 bridge"),

        new("Personalize", "Appearance mode", "BtnThemeSystem", Keywords: "主题 浅色 深色 暗色 亮色 跟随系统 theme light dark"),
        new("Personalize", "Accent colour", "CmbAccent", Keywords: "强调色 主题色 配色 颜色 color accent"),
        new("Personalize", "Window background", "CmbMaterial", Keywords: "材质 云母 亚克力 透明 背景 mica acrylic"),
        new("Personalize", "Window corners", "BtnStyleWin11", Keywords: "圆角 直角 窗口样式 Win11 Win10"),
        new("Personalize", "CPU and GPU status", "ChkUiStatusBar", Keywords: "状态栏 温度 占用率 频率 风扇转速 status bar"),
        new("Personalize", "GPU mode controls", "ChkUiGpuBar", Keywords: "显卡模式栏 GPU bar"),
        new("Personalize", "Refresh rate controls", "ChkUiRefreshRateBar", Keywords: "刷新率 显示栏 Hz"),
        new("Personalize", "Tool shortcuts", "ChkUiWidgetBar", Keywords: "快捷栏 快捷入口 小组件 widgets"),

        new("Tuning", "CPU scheduling", "CmbCpuPowerSource", "cpu", "CPU调度"),
        new("Tuning", "Maximum CPU frequency", "SldCpuMaxFreq", "cpu", "限频 CPU频率 频率上限 MHz"),
        new("Tuning", "CPU boost mode", "CmbBoostMode", "cpu", "睿频 加速 boost turbo"),
        new("Tuning", "Energy preference (EPP)", "SldCpuEpp", "cpu", "能效偏好 能源性能首选项 EPP"),
        new("Tuning", "Active CPU cores", "ExpCoreParking", "cpu", "核心停放 停核 core parking"),
        new("Tuning", "CPU power and undervolting", "TabVoltage", "voltage",
            "降压 电压偏移 核心 缓存 核显 功耗限制 长时功耗 短时功耗 倍频 XTU PL1 PL2 TS ThrottleStop voltage undervolt offset cache ratio mV"),
        new("Tuning", "GPU overclocking", "ChkEnableGpuOverclocking", "gpu", "超频 显卡 核心频率 显存频率 GPU clock VRAM"),
        new("Tuning", "Monitor", "TabDiagnostics", "diagnostics", "实时监控 CPU温度 GPU温度 诊断 转速 传感器 telemetry sensors temperature"),
        new("Tuning", "Legacy driver controls", "TabAdvanced", "advanced",
            "高级调校 旧版 驱动 高级设置 温度墙 PROCHOT TAU Dynamic Boost"),
        new("Overlay", "FPS counter", "ChkShowFps", Keywords: "帧率 帧数 显示FPS framerate"),
        new("Overlay", "Enable overlay", "ChkEnableOverlay", Keywords: "启用浮窗 OSD HUD"),
        new("Overlay", "Overlay theme", "CmbOverlayTheme", Keywords: "浮窗主题 HUD theme"),
        new("Overlay", "Horizontal Position", "CmbHorizontalPos", Keywords: "水平位置 左右 HUD position"),
        new("Overlay", "Vertical Position", "CmbVerticalPos", Keywords: "垂直位置 上下 HUD position"),
        new("Overlay", "Overlay size", "SldHudScale", Keywords: "浮窗缩放 大小 比例 HUD scale"),
        new("Overlay", "Background Opacity", "SldOpacity", Keywords: "背景透明度 浮窗透明度 HUD opacity"),
        new("Overlay", "Text Opacity", "SldTextOpacity", Keywords: "文字透明度 字体透明度 HUD opacity"),
        new("Overlay", "Metric columns", "ExpOverlayMetrics", Keywords: "指标栏 硬件指标 添加指标 显示曲线 HUD graphs"),
        new("Update", "Automatic updates", "ChkAutoUpdate", Keywords: "自动更新 auto update"),
        new("About", "Open logs folder", "BtnOpenLogs", Keywords: "日志 崩溃报告 crash logs"),
        new("About", "Diagnostics", "ExpAboutDiagnostics", Keywords: "故障排查 运行诊断 设备信息 troubleshooting"),
    ];

    private sealed record Entry(SettingsLink Link, string Title, string All);
    private readonly Entry[] _index;
    private readonly Dictionary<string, SettingsLink> _pages;

    internal SettingsCatalog(Func<string, string> translate, string servicesLabel)
    {
        _pages = Destinations.Where(d => d.Target is null).ToDictionary(d => d.Page, StringComparer.Ordinal);
        _index = Destinations.Select(d =>
        {
            string title = d.Page == "Services" ? servicesLabel : translate(d.TitleKey);
            string parent = _pages[d.Page].TitleKey;
            return new Entry(d, Fold(title), Fold($"{title} {d.TitleKey} {d.Keywords} {translate(parent)} {parent}"));
        }).ToArray();
    }

    internal SettingsLink Page(string tag) => _pages[tag];
    internal static IReadOnlyList<SettingsLink> All => Destinations;

    internal IEnumerable<SettingsLink> Search(string? query)
    {
        string[] words = (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(Fold).Where(term => term.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        if (words.Length == 0) return Array.Empty<SettingsLink>();

        string phrase = string.Concat(words);
        return _index.Where(e => words.All(word => e.All.Contains(word, StringComparison.Ordinal)))
            .OrderBy(e => e.Title == phrase ? 0 : e.Title.StartsWith(phrase, StringComparison.Ordinal) ? 1 :
                e.Title.Contains(phrase, StringComparison.Ordinal) ? 2 : e.All.Contains(phrase, StringComparison.Ordinal) ? 3 : 4)
            .Select(e => e.Link);
    }

    private static string Fold(string value)
    {
        // Handle full-width input and international scripts, including combining vowel signs.
        // A TextBox may briefly contain an unmatched surrogate while the user edits a query.
        try { value = value.Normalize(NormalizationForm.FormKC); }
        catch (ArgumentException) { }
        var key = new StringBuilder(value.Length);
        foreach (char c in value)
            if (char.IsLetterOrDigit(c) || char.GetUnicodeCategory(c) is
                    UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)
                key.Append(char.ToUpperInvariant(c));
        return key.ToString();
    }
}
