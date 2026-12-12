using System.Text.Json.Nodes;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using MegaCrit.Sts2.Core.Saves.Validation;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// With any mod loaded the game switches to a separate save tree (steam\&lt;id&gt;\modded\profileN) that starts
/// empty, so a player who turns this mod on would lose their unlocks and the ascensions they had reached.
/// After the game loads that profile's progress, this lifts it to the standard profile with the same number: each
/// character's highest ascension, its win and loss counts per mode (standard, blitz and dread, solo and multiplayer)
/// when the profile has no runs in any mode (some unlocks depend on having played; see CarryCounts for how the
/// standard file's counts are read, including the pre-0.115 flat shape), the profile's highest multiplayer ascension and the furthest state of each unlock (epoch).
/// Blitz ascension is left alone: only the modded save has it.
///
/// It only ever raises values, copies the modded profile's progress file to a dated backup before changing it (only when something
/// will change, and nothing is ever deleted),
/// never writes to the standard profile, and can run on every launch. A failure
/// is logged and leaves the game's own progress as loaded. Turn it off with "carry_progress": false in the
/// player's config.json.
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

            JsonNode? standard = JsonNode.Parse(File.ReadAllText(standardFile));
            if (standard == null) return;
            ProgressState progress = __instance.Progress;

            // First work out what would change, without touching anything. The aim is that turning a mod on
            // never costs the player an ascension or an unlock.
            var characters = new List<(ModelId Id, int Max, int Preferred, int[]? Wins, int[]? Losses)>();
            int? schema = standard["schema_version"] is JsonValue sv && sv.TryGetValue(out int sver) ? sver : null;
            MainFile.Logger.Info($"Carry-over: profile {profile}, unmodded schema_version {(schema?.ToString() ?? "unreadable")}.");
            foreach (JsonNode? entry in standard["character_stats"]?.AsArray() ?? [])
            {
                string? id = entry?["id"]?.GetValue<string>();
                if (id == null) continue;

                CarryCounts.Entry read = CarryCounts.Read(entry!, id, schema, m => MainFile.Logger.Warn(m));
                int max = read.Max;

                ModelId model = ModelId.Deserialize(id);
                CharacterStats? stats = progress.GetStatsForCharacter(model);
                int haveMax = stats?.MaxAscension ?? 0;
                int[]? haveWins = stats == null ? null : ModeArray(stats, m => m.TotalWins);
                int[]? haveLosses = stats == null ? null : ModeArray(stats, m => m.TotalLosses);
                bool raiseMax = haveMax < max;
                // Only a character with no runs on record here takes the standard counts. Some unlocks
                // depend on having played (the game opens the Fool once Defect has a run), but counts a
                // profile has already built up are its own and are left alone.
                // "Has runs" is any of the six modes holding a win or a loss, not their sum.
                (int[] Wins, int[] Losses)? counts = stats == null ? CarryCounts.Plan(read, new int[6], new int[6])
                    : CarryCounts.Plan(read, ModeArray(stats, m => m.TotalWins), ModeArray(stats, m => m.TotalLosses));
                bool takeCounts = counts != null;
                MainFile.Logger.Info(CarryCounts.Describe(id, read, schema, haveMax, haveWins, haveLosses, takeCounts, raiseMax));
                if (!read.Has) continue;
                if (!raiseMax && !takeCounts) continue;
                // The player's chosen ascension stays; a character the profile hasn't touched takes the
                // standard one.
                int preferred = raiseMax && haveMax == 0 && (stats?.PreferredAscension ?? 0) == 0
                    ? read.Preferred >= 0 ? read.Preferred : max : -1;
                characters.Add((model, raiseMax ? max : -1, preferred, counts?.Wins, counts?.Losses));
            }

            var epochs = new List<(string Id, EpochState State)>();
            foreach (JsonNode? entry in standard["epochs"]?.AsArray() ?? [])
            {
                string? id = entry?["id"]?.GetValue<string>();
                EpochState state = Rank(entry?["state"]?.GetValue<string>());
                if (id == null || state == EpochState.None) continue;

                EpochState current = progress.Epochs.FirstOrDefault(e => e.Id == id)?.State ?? EpochState.None;
                if (current < state) epochs.Add((id, state));
            }

            // Multiplayer ascension is one value for the whole profile, not per character. Same rule as a
            // character: raise the max, and take the standard preferred one only if this profile has neither.
            int mpMax = standard["max_multiplayer_ascension"]?.GetValue<int>() ?? 0;
            bool raiseMp = progress.MaxMultiplayerAscension < mpMax;
            int mpPreferred = raiseMp && progress.MaxMultiplayerAscension == 0 && progress.PreferredMultiplayerAscension == 0
                ? standard["preferred_multiplayer_ascension"]?.GetValue<int>() ?? mpMax : -1;

            MainFile.Logger.Info($"Carry-over: {epochs.Count} unlocks to add, multiplayer max here {progress.MaxMultiplayerAscension} vs standard {mpMax} -> " +
                (raiseMp ? $"raise to {mpMax}." : "unchanged."));
            if (characters.Count + epochs.Count == 0 && !raiseMp)
            {
                MainFile.Logger.Info($"Carry-over: nothing to add from standard profile {profile}.");
                return;
            }

            // There is a difference, so keep a dated copy of the profile as it is on disk before the first
            // change (the game saves the merged state on its own from then on). If the copy can't be made,
            // nothing is merged this launch. Nothing is ever deleted.
            string moddedFile = ProjectSettings.GlobalizePath(UserDataPathProvider.GetAccountScopedBasePath(null)
                .PathJoin(ProgressSaveManager.GetProgressPathForProfile(profile, true)));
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

            foreach (var c in characters)
            {
                CharacterStats stats = progress.GetOrCreateCharacterStats(c.Id);
                if (c.Preferred >= 0) stats.PreferredAscension = c.Preferred;
                if (c.Max >= 0) stats.MaxAscension = c.Max;
                if (c.Wins != null && c.Losses != null)
                {
                    CharacterModeStats[] modes = Modes(stats);
                    for (int i = 0; i < modes.Length; i++) { modes[i].TotalWins = c.Wins[i]; modes[i].TotalLosses = c.Losses[i]; }
                }
            }
            foreach (var e in epochs) progress.ObtainEpochOverride(e.Id, e.State);
            if (mpPreferred >= 0) progress.PreferredMultiplayerAscension = mpPreferred;
            if (raiseMp) progress.MaxMultiplayerAscension = mpMax;

            // The game closes gaps in its own timeline when it loads a save: an unlock whose parent is
            // revealed gets its slot. Carried epochs need the same, or the Fool is earned with no slot to
            // reveal it in. Loading the merged state back through the game's own code does exactly that.
            __instance.Progress = ProgressState.FromSerializable(progress.ToSerializable(), new DeserializationContext());
            __instance.SaveProgress();
            if (copy != null) MainFile.Logger.Info($"Carry-over: the profile before the change is kept at {ModFiles.Show(copy)}.");
            MainFile.Logger.Info($"Carried over from standard profile {profile} into modded profile {profile}: {characters.Count} characters raised, {epochs.Count} unlocks" +
                (raiseMp ? $", multiplayer ascension {mpMax}." : "."));
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Carrying progress over failed: {e}");
        }
    }

    /// <summary>A character's six mode records, in the order of <see cref="CarryCounts.Modes"/>.</summary>
    private static CharacterModeStats[] Modes(CharacterStats s) =>
    [
        s.StandardStats, s.StandardStatsMultiplayer, s.BlitzStats, s.BlitzStatsMultiplayer, s.DreadStats, s.DreadStatsMultiplayer,
    ];

    private static int[] ModeArray(CharacterStats s, Func<CharacterModeStats, int> pick) => Modes(s).Select(pick).ToArray();

    private static EpochState Rank(string? state) => state switch
    {
        "not_obtained" => EpochState.NotObtained,
        "obtained_no_slot" => EpochState.ObtainedNoSlot,
        "obtained" => EpochState.Obtained,
        "revealed" => EpochState.Revealed,
        _ => EpochState.None,
    };
}
