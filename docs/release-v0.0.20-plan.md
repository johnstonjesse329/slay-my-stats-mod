# Release plan: v0.0.20

Status: test build `v0.0.20-test.1`, not yet released. Nothing here has been played in the game.

## What it contains

- **Click count.** Each help entry (card, shop, grid, map_pick, rest, event, ancient, card_select, old map) now
  carries `clicks` (a number) and `asked` (a bool). `clicks` counts the player's own presses of the
  suggestion button that actually showed words; a press that shows nothing, or puts the words away, counts
  nothing. `asked` is true when `clicks` is above 0. A screen that was opened and never clicked is written as an
  explicit entry with `clicks: 0`, `asked: false`, not as a missing entry.
- **Older entries** (no count) are counted on from a starting value, then the new click is added (`HelpLog.cs`
  `CountClick`), so restored in-progress runs keep working. An entry starts at 1 if asked and 0 if not, except
  `map_pick`, which starts at 0 (the older version marked it asked when the screen opened, with no press), and the
  legacy `map` entry, which starts at 1 (it was only written after a press). On the site only a `map_pick` entry
  with no clicks reads as unknown; other kinds go by `asked`.
- **Map presses with no `map_pick` entry yet.** A floor's first `map_pick` entry takes over the count of that
  floor's legacy `map` entry, so a press made on the map before the bot's answer arrived, or while looking at the
  map during that floor's fight, counts on that floor's `map_pick`.
- **Frame rate fix.** The display settings are held in memory and re-read on a tick box change, a new run, a
  new room or the window regaining focus; a hand edit of `config.json` applies at the next of those.
- **Advice rev 54 is identity only.** `data/advice.json` goes from rev 53 to 54 because the advice code
  fingerprint changed (AdviceIdentity). No advice values changed. `Probe adviceid` confirms rev 54 matches the
  newest history rev and the fingerprint holds.

## Follow-up release (after v0.0.20)

- **Map click counts.** A map press made before the bot's answer also counts on the floor's restored open
  `map_pick` entry, and a press after the floor's move adds no second `map_pick`.
- **Advice rev 55 is identity only.** `data/advice.json` goes from rev 54 to 55 because the advice code
  fingerprint changed. No advice values changed.

## Checks already run on the test build

`check_patches`, `check_secrets`, `hook_coverage` and `dotnet build -c Release` pass; the Probe probes `clicks`, `help`,
`adviceid` and `loghealth` pass. The `clicks` probe includes a multi-node `map_pick` screen that must leave an
explicit `clicks: 0` entry. On the source with the frame rate fix, `python tools/check_per_frame.py` and the Probe
`settings-cache` check pass.

## Play test (owner, in game)

1. Start a run with suggestions on. On a floor with several map nodes, open the map and do not click the
   question mark. Leave the floor. Expect the `map_pick` entry: `clicks` 0, `asked` false.
2. On the next multi-node map, click the question mark three times (show, hide, show). Expect `clicks` 2,
   `asked` true, still one entry for that floor.
3. Open a card reward and take a card without clicking the question mark. Expect that card entry: `clicks` 0.
4. Finish or abandon the run and let it upload to gamma. On the run page, entries from steps 1 and 3 read
   "Not asked", entries from step 2 read "Asked", and none read "Not recorded".
5. With a partner on an older mod version (multiplayer run), their copy still reads "Not recorded".
6. No crash, no error line in the game log from the mod, upload succeeds.

## Build and stage

From a clean checkout of the release commit (the tag, once the owner approves the version):

```
dotnet build -c Release
python tools/check_patches.py
python tools/check_secrets.py
python tools/check_per_frame.py
dotnet run -c Release --project Probe -- adviceid
dotnet run -c Release --project Probe -- settings-cache
dotnet run -c Release --project Probe -- hover-cache
.\workshop\stage.ps1 -Uploads On
```

`stage.ps1` builds the `ExportRelease` configuration itself and bundles prod's live pick model and stats snapshot.
To ship the exact model that was tested, pass `-PicksFile <picks.json.gz>`. Staging uploads nothing. The Workshop
upload itself (`.\workshop\.uploader\ModUploader.exe upload -w workshop`) is an owner step.

## Workshop change note (DRAFT, needs owner approval; `workshop/workshop.json` is not edited)

> Your runs now record whether you clicked the suggestion button on each screen, and how many times. The run
> page shows Asked or Not asked for each pick.

## Rollback

- Re-upload v0.0.19 to the same Workshop item: check out tag `v0.0.19`, build, `workshop/stage.ps1`, upload.
- The game loads the higher version, so a local v0.0.20 beats a re-uploaded v0.0.19 Workshop copy until it is
  removed: remove any local v0.0.20 from `<game>\mods\SlayMyStats` so the Workshop copy loads.
- The site accepts both formats; runs already uploaded by v0.0.20 stay valid.
- A run in progress across an update keeps "Not recorded" for entries restored from before the update.
- A run continued on the older version after a rollback can upload `asked: true` beside a stale `clicks: 0`, which
  the run page reads as "Not asked" (only runs in progress across the rollback).
- There is no kill-switch beyond players turning suggestions off in Settings.

## Stop criteria

Stop the rollout and roll back on any of: a crash or the mod failing to load; failed uploads that v0.0.19 did
not have; wrong counts (a click counted without a press, a pressed screen showing 0, or a second entry for the
same floor and screen).

The wrong-count criteria exclude three known cases that the older version has too:

- A shop gets a second entry when the question mark is pressed after buying a card (entries match on the exact
  options).
- A press that shows only card-removal words in a shop with no cards left is not counted.
- With card suggestions off and path hints on, no `map_pick` entry is written (the legacy `map` entry carries the
  click).

Known gaps in the follow-up release's map click counts:

- A press made while a floor's only `map_pick` is already closed (a node was picked before the bot answered and the
  press came during travel, or the game was quit mid-travel and continued) counts on the legacy `map` entry only.
- When the options change on one floor and the first `map_pick` was never taken, a press before the new answer
  counts on the older entry.
