using System.Text.Json;
using PreySense.Core.Mcp;

namespace PreySense.Tests;

[TestClass]
public sealed class McpPowerSourceTests
{
    [TestMethod]
    [DataRow(true, 100, "Ac")]
    [DataRow(false, 0, "Battery")]
    public void PowerFieldsAgreeOnTheWire(bool onAc, int percent, string expectedKind)
    {
        var source = McpPowerSource.FromStatus(true, onAc, percent);
        var json = JsonSerializer.SerializeToElement(source, PerformixMcpProtocol.JsonOptions);
        Assert.AreEqual(expectedKind, json.GetProperty("kind").GetString());
        Assert.AreEqual(onAc, json.GetProperty("is_ac_connected").GetBoolean());
        Assert.AreEqual((double)percent, json.GetProperty("battery_percent").GetDouble());
    }

    [TestMethod]
    public void UnknownBatteryLevelKeepsKnownLineStatus()
    {
        var source = McpPowerSource.FromStatus(true, true, float.NaN);
        var json = JsonSerializer.SerializeToElement(source, PerformixMcpProtocol.JsonOptions);
        Assert.AreEqual("Ac", json.GetProperty("kind").GetString());
        Assert.IsTrue(json.GetProperty("is_ac_connected").GetBoolean());
        Assert.IsFalse(json.TryGetProperty("battery_percent", out _));
    }

    [TestMethod]
    public void FailedReadDoesNotClaimAcOrBattery()
    {
        var source = McpPowerSource.FromStatus(false, false, float.NaN);
        var json = JsonSerializer.SerializeToElement(source, PerformixMcpProtocol.JsonOptions);
        Assert.AreEqual("Unknown", json.GetProperty("kind").GetString());
        Assert.IsFalse(json.TryGetProperty("is_ac_connected", out _));
        Assert.IsFalse(json.TryGetProperty("battery_percent", out _));
    }
}
