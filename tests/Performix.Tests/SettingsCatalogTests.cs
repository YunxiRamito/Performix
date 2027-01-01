using System.Xml.Linq;
using Predex.WinUI.Services;

namespace PreySense.Tests;

[TestClass]
public sealed class SettingsCatalogTests
{
    private readonly SettingsCatalog _catalog = new(static key => key switch
    {
        "Power and battery" => "电源与电池",
        "On battery" => "使用电池时",
        "General" => "常规",
        "Tuning" => "性能调校",
        "Limit charging to 80%" => "充电上限 80%",
        "CPU power and undervolting" => "CPU 功耗与降压",
        "Open logs folder" => "打开日志文件夹",
        _ => key
    }, "Acer 服务");

    [TestMethod]
    [DataRow("  降压  ", "Tuning", "TabVoltage")]
    [DataRow("PL-1", "Tuning", "TabVoltage")]
    [DataRow("ＸＴＵ", "Tuning", "TabVoltage")]
    [DataRow("cpu cache", "Tuning", "TabVoltage")]
    [DataRow("80％", "Power", "ChkBatteryLimit")]
    [DataRow("卓越性能", "Power", "ExpPowerPlans")]
    [DataRow("power plan", "Power", "ExpPowerPlans")]
    [DataRow("电池   保护", "Power", "ChkBatteryLimit")]
    [DataRow("使用电池时", "Power", "CmbBatteryPowerMode")]
    [DataRow("on battery power", "Power", "CmbBatteryPowerMode")]
    [DataRow("USB 充电", "Power", "CmbUsbCharging")]
    [DataRow("常规 mcp", "General", "ChkMcpBridge")]
    [DataRow("开机自启", "General", "ChkRunOnStartup")]
    [DataRow("帧率", "Overlay", "ChkShowFps")]
    [DataRow("浮窗缩放", "Overlay", "SldHudScale")]
    [DataRow("背景透明度", "Overlay", "SldOpacity")]
    [DataRow("文字透明度", "Overlay", "SldTextOpacity")]
    [DataRow("指标栏", "Overlay", "ExpOverlayMetrics")]
    [DataRow("HUD graphs", "Overlay", "ExpOverlayMetrics")]
    [DataRow("垂直位置", "Overlay", "CmbVerticalPos")]
    [DataRow("状态栏", "Personalize", "ChkUiStatusBar")]
    [DataRow("快捷栏", "Personalize", "ChkUiWidgetBar")]
    [DataRow("日志", "About", "BtnOpenLogs")]
    [DataRow("Acer", "Services", null)]
    [DataRow("电源与电池", "Power", null)]
    [DataRow("RGB", "Lighting", null)]
    [DataRow("风扇曲线", "Fans", null)]
    public void FirstHitOpensExpectedDestination(string query, string page, string? target)
    {
        var link = _catalog.Search(query).First();
        Assert.AreEqual(page, link.Page);
        Assert.AreEqual(target, link.Target);
    }

    [TestMethod]
    public void SupportsTranslationAndEnglishAliasesWithoutSwitchingCulture()
    {
        var french = new SettingsCatalog(key => key == "Run on Startup" ? "Lancer au démarrage" : key, "Services Acer");
        Assert.AreEqual("ChkRunOnStartup", french.Search("de\u0301marrage").Single().Target);
        Assert.AreEqual("ChkRunOnStartup", french.Search("startup").Single().Target);
        var hindi = new SettingsCatalog(key => key == "Language" ? "भाषा" : key, "Acer");
        Assert.AreEqual("CmbLanguage", hindi.Search("भाषा").Single().Target);
    }

    [TestMethod]
    public void EmptyInvalidOrUnmatchedQueriesCannotActivateAnything()
    {
        foreach (string? query in new[] { null, "", "   ", " %  #", "\ud800", "not-a-real-option", "usb mcp" })
            Assert.IsFalse(_catalog.Search(query).Any());
    }

    [TestMethod]
    public void AllSettingsLinksPointAtOneExistingPageAndVisibleSection()
    {
        string app = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "src", "Performix.App"));
        string shell = File.ReadAllText(Path.Combine(app, "Shell", "ShellWindow.xaml.cs"));
        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var link in SettingsCatalog.All)
        {
            var parent = _catalog.Page(link.Page);
            Assert.IsNull(parent.Target);
            StringAssert.Contains(shell, $"[\"{link.Page}\"] = typeof({link.Page}Page)");
            if (link.Target is null) continue;
            Assert.IsTrue(targets.Add(link.Target), $"Duplicated settings ID {link.Target}");
            var page = XDocument.Load(Path.Combine(app, "Pages", link.Page + "Page.xaml"));
            var hits = page.Descendants().Where(e =>
                (string?)e.Attribute("AutomationProperties.AutomationId") == link.Target).ToList();
            Assert.AreEqual(1, hits.Count, $"{link.Target} on {link.Page}");
            if (link.Page != "Tuning") { Assert.IsNull(link.Section); continue; }
            Assert.IsNotNull(link.Section);
            string tab = "Tab" + char.ToUpperInvariant(link.Section[0]) + link.Section[1..];
            Assert.IsTrue(page.Descendants().Any(e =>
                (string?)e.Attribute("AutomationProperties.AutomationId") == tab), tab);
        }
    }
}
