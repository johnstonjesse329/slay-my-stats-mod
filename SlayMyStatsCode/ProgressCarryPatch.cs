using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using MegaCrit.Sts2.Core.Saves.Validation;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// With any mod loaded the game switches to a separate save tree (steam\&lt;id&gt;\modded\profileN) that starts
/// empty, so a player who turns this mod on would lose their unlocks, discoveries and the ascensions they had reached.
/// After the game loads that profile's progress, this brings it up to the standard profile with the same number.
///
/// The standard file is read through the game's own migration chain and <c>ProgressState.FromSerializable</c>, in memory
/// (<see cref="CarrySource"/>); a file that can't be read cleanly, or that is newer than this game version supports,
/// skips the carry-over for the launch with a warning that says why. What is merged, and how, depends on whether the
/// modded profile has ever been played, decided once before anything is copied (<see cref="CarryMerge"/>): a fresh
/// profile is seeded with the whole standard profile once (recorded by <see cref="CarrySeeded"/>), a played one only gets
/// what can never go wrong by repeating (further epochs, higher ascension limits, more discoveries, entries it lacks).
/// <see cref="CarryFields"/> lists the rule for every saved field. The merge is staged on a copy of the profile and
/// loaded back through the game before it replaces the live state, so a half-applied merge is never live.
///
/// The modded profile's progress file is copied to a dated backup in the mod's storage before it is changed (only when
/// something will change, and nothing is ever deleted); the standard profile is never written. A failure is logged and
/// leaves the game's own progress as loaded. Turn it off with "carry_progress": false in the player's config.json.
/// </summary>
[HarmonyPatch(typeof(ProgressSaveManager), nameof(ProgressSaveManager.LoadProgress))]
public static class ProgressCarryPatch
{
    [HarmonyPostfix]
    public static void Postfix(ProgressSaveManager __instance)
    {
        MainFile.Logger.Info("Carry-over: progress loaded, checking the standard profile.");
        try
        {
            string userDir = ModFiles.UserRoot;
            if (!ModConfig.CarryProgressEnabled(userDir, MainFile.ModDir()))
            {
                MainFile.Logger.Info("Carry-over is turned off in the config.");
                return;
            }

            int profile = Traverse.Create(__instance).Field("_profileIdProvider").GetValue<IProfileIdProvider>().CurrentProfileId;
            // Slot N of the standard profiles is slot N of the modded ones: the game picks both by the same
            // number, so each person's modded profile is lifted by their own standard progress and nobody
            // else's.
            string standardPath = ProgressSaveManager.GetProgressPathForProfile(profile, false);
            string standardFile = ProjectSettings.GlobalizePath(UserDataPathProvider.GetAccountScopedBasePath(null).PathJoin(standardPath));
            if (ProgressSaveManager.GetProgressPathForProfile(profile, true) == standardPath || !File.Exists(standardFile))
            {
                MainFile.Logger.Info($"Carry-over: no standard progress for profile {profile} at {standardFile}.");
                return;
            }

            (SerializableProgress? src, string? skip, string note) = CarrySource.Read(standardFile);
            MainFile.Logger.Info($"Carry-over: profile {profile}, standard progress read through the game's own loader: {note}.");
            if (src == null)
            {
                MainFile.Logger.Warn($"Carry-over skipped for profile {profile} this launch: {skip}. The modded profile is left as the game loaded it.");
                return;
            }

            SerializableProgress dest = __instance.Progress.ToSerializable();
            string moddedFile = ProjectSettings.GlobalizePath(UserDataPathProvider.GetAccountScopedBasePath(null)
                .PathJoin(ProgressSaveManager.GetProgressPathForProfile(profile, true)));

            // Fresh or played is decided here, once, from the profile as it is before anything is copied.
            string saves = Path.GetDirectoryName(moddedFile) ?? "";
            string history = Path.Combine(saves, "history");
            var evidence = new CarryMerge.Evidence(
                CarrySeeded.IsSeeded(profile, dest.UniqueId),
                Directory.Exists(history) && Directory.EnumerateFiles(history, "*.run").Any(),
                Directory.Exists(saves) && Directory.EnumerateFiles(saves, "current_run*.save").Any());
            string? played = CarryMerge.PlayedReason(dest, src, evidence);
            bool fresh = played == null;
            MainFile.Logger.Info(fresh
                ? $"Carry-over: modded profile {profile} is fresh (no runs of its own, never seeded): it takes the whole standard profile."
                : $"Carry-over: modded profile {profile} counts as played ({played}): only the additions that are safe to repeat.");

            CarryMerge.Report report = CarryMerge.Apply(src, dest, fresh);
            foreach (string line in report.Lines)
            {
                if (line.StartsWith("WARN ")) MainFile.Logger.Warn("Carry-over: " + line[5..]);
                else MainFile.Logger.Info("Carry-over: " + line);
            }

            // Stage: the merged copy goes back through the game's own loading (it closes gaps in the epoch timeline,
            // clamps values) before it becomes the live state.
            var ctx = new DeserializationContext();
            ProgressState merged = ProgressState.FromSerializable(dest, ctx);
            foreach (ValidationError error in ctx.Errors) MainFile.Logger.Info($"Carry-over: progress parse: {error}");

            if (!report.Changed)
            {
                MainFile.Logger.Info($"Carry-over: nothing to add from standard profile {profile}.");
                MarkSeeded(profile, fresh, src, dest.UniqueId, standardFile);
                return;
            }

            // There is a difference, so keep a dated copy of the profile as it is on disk before the first
            // change. If the copy can't be made, nothing is merged this launch. Nothing is ever deleted.
            string? copy = null;
            if (File.Exists(moddedFile))
            {
                string backups = Path.Combine(userDir, "backups", $"modded-profile{profile}");
                // The game's own save is only read; the dated copy goes into the mod's storage.
                // Two launches in the same second must not overwrite each other's copy.
                string stamp = Path.Combine(backups, $"progress-{DateTime.Now:yyyyMMdd-HHmmss}");
                copy = stamp + ".save";
                for (int n = 2; ModFiles.Exists(copy); n++) copy = $"{stamp}-{n}.save";
                ModFiles.WriteAllBytes(copy, File.ReadAllBytes(moddedFile));
            }

            __instance.Progress = merged;
            __instance.SaveProgress();
            if (copy != null) MainFile.Logger.Info($"Carry-over: the profile before the change is kept at {ModFiles.Show(copy)}.");

            // SaveProgress logs a failure and moves on; a seed is only recorded once the file holds the merged profile.
            bool saved = CarryMerge.SameContent(File.ReadAllText(moddedFile), merged.ToSerializable());
            if (!saved) MainFile.Logger.Error($"Carry-over: the merged profile {profile} is not what is on disk after saving; it is not recorded as seeded.");
            else MarkSeeded(profile, fresh, src, dest.UniqueId, standardFile);
            MainFile.Logger.Info($"Carried over from standard profile {profile} into modded profile {profile} ({(fresh ? "seeded" : "additions only")}): {report.Lines.Count(l => !l.StartsWith("WARN "))} field groups changed.");
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Carrying progress over failed: {e}");
        }
    }

    /// <summary>Record that the profile has been seeded, but only when the standard profile had something to seed from;
    /// otherwise a later launch can still seed it once the player has played the standard game.</summary>
    private static void MarkSeeded(int profile, bool fresh, SerializableProgress src, string uniqueId, string standardFile)
    {
        if (!fresh) return;
        if (!CarryMerge.SourceHasRuns(src))
        {
            MainFile.Logger.Info($"Carry-over: standard profile {profile} has no runs yet, so modded profile {profile} is not marked as seeded.");
            return;
        }
        CarrySeeded.Mark(profile, uniqueId, standardFile);
        MainFile.Logger.Info($"Carry-over: modded profile {profile} is now marked as seeded; it is never seeded again.");
    }
}
