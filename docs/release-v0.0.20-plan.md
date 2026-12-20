# Release plan: v0.0.20

Status: test build `v0.0.20-test.1`, not yet released. Nothing here has been played in the game.

## What it contains

- **Click count.** Each help entry (card, shop, grid, map_pick, rest, event, ancient, card_select, old map) now
  carries `clicks` (a number) and `asked` (a bool). `clicks` counts the player's own presses of the
  suggestion button that actually showed words; a press that shows nothing, or puts the words away, counts
  nothing. `asked` is true when `clicks` is above 0. A screen that was opened and never clicked is written as an
  explicit entry with `clicks: 0`, `asked: false`, not as a missing entry.
- **Older entries** (no count) are counted on from a starting value: an older asked entry starts at 1 and an
  older not-asked one at 0, then the new click is added (`HelpLog.cs` `CountClick`), so restored in-progress runs
  keep working. On the site only a `map_pick` entry with no clicks reads as unknown; other kinds go by `asked`.
- **Advice rev 54 is identity only.** `data/advice.json` goes from rev 53 to 54 because the advice code
  fingerprint changed (AdviceIdentity). No advice values changed. `Probe adviceid` confirms rev 54 matches the
  newest history rev and the fingerprint holds.

## Checks already run on the test build

`check_patches`, `check_secrets`, `hook_coverage` and `dotnet build -c Release` pass; the Probe probes `clicks`, `help`,
`adviceid` and `loghealth` pass. The `clicks` probe includes a multi-node `map_pick` screen that must leave an
explicit `clicks: 0` entry.

## Play test (owner, in game)

1. Start a run with suggestions on. On a floor with several map nodes, open the map and do not click the
   question mark. Leave the floor. Expect the `map_pick` entry: `clicks` 0, `asked` false.
2. On the next multi-node map, click the question mark twice (show, then again). Expect `clicks` 2, `asked` true,
   still one entry for that floor.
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
dotnet run -c Release --project Probe -- adviceid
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
- There is no kill-switch beyond players turning suggestions off in Settings.

## Stop criteria

Stop the rollout and roll back on any of: a crash or the mod failing to load; failed uploads that v0.0.19 did
not have; wrong counts (a click counted without a press, a pressed screen showing 0, or a second entry for the
same floor and screen).
