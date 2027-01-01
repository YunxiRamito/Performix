using System;
using System.IO;

namespace PreySense.Core.Configuration;

/// <summary>
/// Snapshot the marker beside the executable once. A settings save or a marker
/// change during the session must never switch the running app to another profile.
/// </summary>
public sealed class InstallationProfile
{
    public static InstallationProfile Current { get; } = new(AppContext.BaseDirectory, File.Exists);

    public bool IsPilot => PilotDataDirectory is not null;
    public bool IsFirstPilotRun { get; }
    internal string? PilotDataDirectory { get; }

    internal InstallationProfile(string executableDirectory, Func<string, bool> fileExists)
    {
        if (!fileExists(Path.Combine(executableDirectory, "Performix.pilot"))) return;

        PilotDataDirectory = Path.Combine(executableDirectory, "PilotData");
        IsFirstPilotRun = !fileExists(Path.Combine(PilotDataDirectory, ConfigurationService.ConfigFileName));
    }
}
