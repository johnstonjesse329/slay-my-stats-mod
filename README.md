# Slay My Stats mod

A Slay the Spire 2 mod that uploads each run to [slay-my-stats.com](https://slay-my-stats.com) when it ends,
so you don't have to sign in and pick your history folder.

On the run-end screen, next to the main menu button, a **View run** button opens the run on the site. It stays greyed (Uploading, Publishing, Run queued) until the site's own list of your runs contains this run, so a click never lands on a missing run. It is not shown when uploads are off for the profile.

## In-game stats

- **Card and relic stats** show pick and win rates in tooltips, including the Card Compendium and Relic Collection.
- **Synergy hints** show what a card or relic gives your deck or wants from it, with counts for matching cards where available.
- **Event stats** show pick and win rates for event choices where data is available.
- **Pick suggestions** use the question mark in the top bar on cards, relics, events, rest sites and shops. Click it to mark the suggested pick.
- **Map suggestions** use the question mark in the top bar on the map. Click it to mark the suggested next room.
- **Run strength** compares damage taken and turns with past wins. Hover over the top-bar indicator for a short summary of
  the act (the whole run once it is won). Click it for the full panel, with a tab for each act with fights and one for the
  run: each fight against the average win, your biggest hit, single-turn records for cards played, bonus energy, Block
  gained, and cards drawn, and a Give feedback button.

Open **Settings → Slay My Stats** to toggle each display or pause uploads. The main menu shows the loaded version.

Use **Send feedback** in that tab, or **Give feedback** in the Run Strength panel to report a fight. The form shows the loaded
mod version and any fight details it will include. Steam identifies your account when you press Send, and the form
returns a feedback number. You can send feedback even with automatic run uploads paused.

For test builds, set `"feedbackSite": "gamma"` to send reports to the configured Gamma inbox.

## Install

Subscribe on the [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3838251909).

### Manual install

If you subscribed on the Workshop, unsubscribe before switching to the manual copy.

1. Close the game.
2. Under **Assets** on the [latest release](https://github.com/johnstonjesse329/slay-my-stats-mod/releases/latest), download the ZIP named `SlayMyStats-v<version>.zip` and extract it.
3. On Windows, double-click `Install.cmd` in the extracted folder and skip to step 6. To copy the files yourself, right-click Slay the Spire 2 in Steam and choose **Manage → Browse local files**.
4. Open the `mods` folder, creating it if it isn't there.
5. Copy the `SlayMyStats` folder into it. You should end up with `mods\SlayMyStats\SlayMyStats.dll`.
6. Start the game. If it asks about loading mods, agree, and restart it if needed.

To update a manual install, close the game and repeat these steps with the newer ZIP. To uninstall it, remove
`mods/SlayMyStats`. If you switch back to the Workshop, remove the manual copy before subscribing.

## What it sends

Your Steam ID, a short-lived Steam ticket that says this Steam account is playing, and each run as the game
saves it, with a log of each fight and, in multiplayer, everyone's chest votes and rock paper scissors rolls. Runs you played unmodded before installing it are sent too.

## Choosing what uploads

By default the mod uploads every run from every profile, exactly as the game saved it. A co-op run file already contains your partners' Steam IDs, so they upload too, and the site uses them to link a co-op run to each player's copy of it. A settings file lets you pause uploads, choose which profiles upload, and blank your partners' IDs. The steps are below.

### Changing a setting

1. Press Win+R, paste `%APPDATA%\SlayTheSpire2\steam` and press Enter. Open the folder named with your Steam ID, then `mod_data\slaymystats-9acc95b6b7835a12\data`.
2. Open `config.json` in Notepad. The mod creates it with the defaults the first time it runs; if it isn't there yet, start the game once with the mod on.
3. Change a value and save.

The file holds one JSON object. Keep the commas between lines, and the quotes around names and text:

```json
{
  "uploadsEnabled": true,
  "profiles": "all",
  "shareMultiplayerIds": true,
  "carry_progress": true
}
```

### The settings

- `uploadsEnabled` (default `true`): `false` stops all uploads. Set it back to `true` and the mod sends what it skipped, at the end of your next run or the next time you launch the game.
- `profiles` (default `"all"`): which of your game profiles may upload. `"all"`, or a list such as `["profile1"]` or `["profile1", "profile3"]` (`[1, 3]` works too). A profile is one of the game's three save slots; profile 1 is the first. Runs from a profile that isn't listed never upload.
- `shareMultiplayerIds` (default `true`): `false` blanks your co-op partners' Steam IDs in a run before it is sent. Your own ID stays, so the site can tell which player you are. With it off, the site can't link your co-op run to the other players' copies.
- `carry_progress` (default `true`): `false` stops the mod lifting your modded profiles to your normal ones (see [Your saves](#your-saves)).
- `mimic_picks` (default `false`): a local test option. `true` makes the card reward suggestion copy a bot's choice, and keeps a log of each screen in the mod's storage folder (`mimic_log.ndjson`, never uploaded). Read at launch.
- `bot_picks` (default `true`): the bot's network answers on the screens it covers (card rewards, Neow/Ancient relics, shops, rest sites, the map, events, card removes and upgrades, and pick-a-card screens, in solo and co-op) and its pick is the suggestion; Slay My Stats' own suggestion shows where the bot has none. Needs the network files in the `botnet` folder next to the mod's `.dll`. Read at launch.
- `botnet_log` (default `false`): for the author's testing, `true` writes the network's pick for each screen it answers to `botnet_log.jsonl` in the mod's storage folder (it only decides whether the file is written; `bot_picks` starts the network). Nothing in it is uploaded.

For example, to upload only profile 1 and keep your co-op partners' IDs private:

```json
{
  "uploadsEnabled": true,
  "profiles": ["profile1"],
  "shareMultiplayerIds": false
}
```

### What happens to runs the settings skip

A skipped run isn't marked as uploaded, so it goes out later if you change the settings to allow it (runs from before you installed the mod are picked up when you launch the game). Runs already on the site are not removed when you change a setting.

### If the file has a mistake

If the file can't be read, **nothing uploads** until it is fixed. The main menu shows "Slay My Stats: config error, uploads paused". `slay-my-stats-config-error.txt`, next to the config, holds the exact error and the line, and the game log has it too. Fix the file, or delete it to get the defaults back. Once the file reads correctly, uploads resume at the end of your next run or the next time you launch the game.

## Your saves

With any mod loaded, the game keeps its saves in a separate "modded" folder, and it starts empty. So that you don't have to replay ascensions or unlock everything again, Slay My Stats lifts each modded profile to your normal profile in the same slot. Each character's highest ascension, your highest multiplayer ascension, your unlocks, finished tutorials, and what you've discovered in the Compendium and Bestiary all carry over. A new modded profile also gets your wins and losses and run stats. It only ever raises things, and it never changes your normal saves.

To turn this off, set `"carry_progress"` to `false` in `config.json` (see [Changing a setting](#changing-a-setting)). Unsubscribe and the game goes back to your normal saves.

### Backups

Backups of your modded progress are in `%APPDATA%\SlayTheSpire2\steam\<your Steam ID>\mod_data\slaymystats-9acc95b6b7835a12\data\backups\modded-profileN\`, where N is the profile number. Each is named `progress-<date>-<time>.save` and is a copy of the profile as it was just before the mod changed it. The mod only makes one when it is about to change something, and it never deletes any of your files.

To restore one:

1. Close the game.
2. Open `%APPDATA%\SlayTheSpire2\steam\<your Steam ID>\modded\profileN\saves\`. Rename `progress.save` to `progress.save.old`. That keeps what you have now.
3. Copy the backup you want from the backups folder into this folder. Leave the original backup where it is.
4. Rename the copy to `progress.save`.
5. If you don't want the mod to raise the profile again on the next launch, set `"carry_progress"` to `false` in `config.json` before starting the game.

Steam Cloud may keep its own copy of your saves. The backups folder is not synced.

## Turning it off

Switch it off in the game's mod list, unsubscribe from the Workshop, or remove the manually installed folder.

## Development

Needs the game and the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0). Once per clone (and again after main changes), run
`python tools/install_shared_hooks.py` so commits refuse private values (`tools/check_secrets.py`). Setting
`core.hooksPath` to `githooks` by hand switches the shared hooks off; the hooks then print `SHARED HOOKS NOT ACTIVE`
and a push is refused.
Every push also runs `tools/check_pushed_history.py` on its new commits: it refuses a commit whose message or added
lines hold a quoted, dated or attributed remark, one that adds a local-only steering file, and one listed in
`<git common dir>/superseded-commits.txt` (history that was rewritten; move the branch onto its
`refs/rewritten/<branch>` twin and push again).

Worktrees on older branches run their own older hooks. Run `python tools/install_shared_hooks.py` after main
changes (read its `--help`): it installs the current push guard and the main-pull hook from the fetched
`origin/main` once for every worktree, wrapping each worktree's own hooks so branch-specific checks keep
running; `--uninstall` restores the previous `core.hooksPath`.

### Release train

Feature work ends with `python tools/release.py ready <branch> --summary "..."` (the branch is pushed and cut from
`origin/main`); it never touches the game's mod folder or gamma. One release session runs `python tools/release.py train`,
which builds one candidate (`train/<id>`, each ready branch merged onto `origin/main`, conflicting or failing ones
bounced with a reason; the check is `dotnet build -c Release`), then runs `python tools/install_local.py` from the
candidate's worktree: that is the mod's gamma (a `vX-test.N` build pushed to `origin/gamma` and installed into the game).
`install_local.py` refuses anything that is not the active candidate's tip. The queue lives in the git common dir
(`release-queue.json`), never in a commit. `python tools/release.py --help` has the whole workflow;
`SHIP_ALLOW_ADHOC=1` skips the check for humans only. The Workshop upload is not gated by this tool.

Every pushed mod change has its own version: push with `python tools/version.py push <branch>`, which
numbers a test build (`v0.0.7-test.1`, one counter for all branches), tags it and pushes both. Add
`--release` for a release. A plain `git push` of an unversioned mod change is refused.

To check what the public mod or the Workshop has, run `python tools/whats_at.py <branch> [--has PATH] [--grep PATTERN]`
or `python tools/whats_at.py live`. Local branches are not updated by `git fetch`, so answers come from a freshly fetched
remote ref and say `UNVERIFIED` (exit 3) when that fails.

```
.\install.ps1                          # build, point it at the site, copy into <game>\mods\SlayMyStats\
python tools/check_patches.py          # after a game update: fails if a patch no longer fits the game
.\workshop\stage.ps1 -Uploads On       # stage a Workshop release in workshop\content\
.\workshop\.uploader\ModUploader.exe upload -w workshop
```

A release needs the limit check: run `python tools/check_perf.py` (about 8 minutes, needs the game copy) on the
committed tree. A full pass is recorded, and `version.py push <branch> --release` and `stage.ps1` refuse to release
code with no recorded pass. A change to the shipped code, the check or its budgets needs a new pass.

The `copy` (synergy table deep copies) and `parse` (synergy row reads) budgets come from a measured run:
`python tools/check_perf.py --fill`, then review and commit `tools/perf_budgets.json`.

Each release: `check_patches.py`, `check_perf.py`, push with `version.py push <branch> --release`, set `changeNote` in
`workshop\workshop.json`, stage, upload. Set visibility and branches in `workshop.json`, not on the Workshop
page: every upload sends them again.

`docs/upload-line-example.json` is one upload line as the mod writes it (run, `slay_my_stats_mod`, `telemetry`,
`installed_game_version`, `steam_build`); the probe's `storage` test checks the mod's output against it, and the
site's tests can copy it. `slay_my_stats_mod.logHealth` says how the event log fared; see `docs/log-health.md`.

The site's code is in [slay-my-stats](https://github.com/johnstonjesse329/slay-my-stats).

## Credits

Suggestions build on [spirenet](https://github.com/YuuLuo/spirenet) by YuuLuo (MIT). See THIRD_PARTY_NOTICES.md.

## License

MIT
