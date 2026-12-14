using Steamworks;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Which build of the game this session is running, as Steam reports it: the numeric build id and the branch,
/// kept with the game's version string. Steam can't change the installed build while the game runs, so it is read
/// once per session; runs this session watches are stamped with it (see <see cref="Uploader.SteamBuildInfo"/>).
/// Steamworks throws until the game has started Steam, so the read is tried again until it works.
/// </summary>
internal static class SteamBuild
{
    /// <summary>Reads the build when it isn't known yet. Never throws: with no Steam, the build stays unknown.</summary>
    internal static void Capture()
    {
        if (Uploader.SessionSteamBuild != null || string.IsNullOrEmpty(Uploader.InstalledGameVersion)) return;
        try
        {
            int buildId = SteamApps.GetAppBuildId();
            if (buildId <= 0) return;
            // False means the default (public) branch.
            string branch = SteamApps.GetCurrentBetaName(out string name, 256) && !string.IsNullOrEmpty(name) ? name : "public";
            Uploader.SessionSteamBuild = new Uploader.SteamBuildInfo(Uploader.InstalledGameVersion, buildId, branch);
            MainFile.Logger.Info($"Steam build {buildId} on branch {branch} (game {Uploader.InstalledGameVersion}).");
        }
        catch (Exception e)
        {
            // Steamworks throws until Steam is up, and when it isn't running.
            MainFile.Logger.Debug($"Steam build not readable yet: {e.Message}");
        }
    }
}
