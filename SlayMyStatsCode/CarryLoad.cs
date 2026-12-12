using MegaCrit.Sts2.Core.Saves;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Whether the game's own load of the standard profile's progress file is good enough to carry from. The file is read
/// through the game's migration chain, in memory, and anything but a clean read (or a clean migration) skips the
/// carry-over for this launch, so a half-read or partly recovered file is never copied from.
/// </summary>
public static class CarryLoad
{
    /// <summary>Null when the load may be used; otherwise the reason to skip, as a sentence for the log.</summary>
    public static string? SkipReason(ReadSaveStatus status, bool hasData, string? error)
    {
        string detail = string.IsNullOrWhiteSpace(error) ? "" : $" ({error})";
        return status switch
        {
            ReadSaveStatus.Success or ReadSaveStatus.MigrationRequired when hasData => null,
            ReadSaveStatus.Success or ReadSaveStatus.MigrationRequired => $"the game returned no data{detail}",
            ReadSaveStatus.MigrationFailed => $"the game's migration of it failed{detail}",
            ReadSaveStatus.FutureVersion => $"it was written by a newer game version than this one can read{detail}",
            ReadSaveStatus.VersionTooOld => $"it is older than the oldest version the game can migrate{detail}",
            ReadSaveStatus.RecoveredWithDataLoss => $"the game could only recover part of it{detail}",
            _ => $"the game could not read it cleanly: {status}{detail}",
        };
    }
}
