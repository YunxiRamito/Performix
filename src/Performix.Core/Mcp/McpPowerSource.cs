using PreySense.Core.Services;
using PreySense.Helpers;

namespace PreySense.Core.Mcp;

/// <summary>All MCP power fields come from one Windows system power status sample.</summary>
public readonly record struct McpPowerSource(bool? IsAcConnected, double? BatteryPercent)
{
    public string Kind => IsAcConnected switch
    {
        true => nameof(PowerSourceKind.Ac),
        false => nameof(PowerSourceKind.Battery),
        null => nameof(PowerSourceKind.Unknown)
    };

    public static McpPowerSource Read()
    {
        bool known = WmiController.TryReadSystemPowerStatus(out bool onAc, out float percent);
        return FromStatus(known, onAc, percent);
    }

    internal static McpPowerSource FromStatus(bool known, bool onAc, float percent) =>
        known ? new(onAc, percent is >= 0 and <= 100 ? Math.Round(percent, 1) : null) : default;
}
