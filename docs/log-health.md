# Event log health in the uploaded run

The event log (`telemetry.log`) is recorded by hooks on the game's own event points. A hook can throw, and some of what
the game does is not gameplay at all. Every upload therefore says how the log fared, with the "debug" flag on or off
and whether or not a log was recorded. Code: `LogHealth.cs` (policy and block), `EventHooks.cs` (the hooks),
`EventLog.cs` (the recorder).

## What a failing hook costs

| Failure | What happens |
|---|---|
| A hook throws | It is caught. One `err` event `{hook, type, msg}` goes into the log (at most 3 per hook per fight; the count is exact), the fight is marked incomplete, and the first failure of each hook is written to the game log. |
| The failing hook marks a boundary (fight end, side or turn start/end, extra turn, hand draw, energy reset, card or potion action start) | Recording stops until the next fight starts, because later events can't be placed. Skipped events are counted as `skippedWhilePaused`. |
| Any other hook | Only that event is skipped; recording goes on. |
| The recorder itself (appending or serializing an event) | The log is off for the rest of the run. `recorderFatal` says why. This is the only way a run loses its whole log. |

A fight marked incomplete makes the in-game run totals (`EventLog.RecordsFor`, `TeamHelpAll`) read as unknown instead of
short. An attempt the player quit and replayed does not count.

Cards that belong to nobody are not gameplay. The game builds them for hover tips of an upgraded card, the card library
and its text filter, and runs the upgrade code on them mid-fight. The card hooks skip them and count the skip under
`ignoredPreview`. Everything that reads an owner, creature or slot treats a missing one as "no slot" rather than throwing.

## The block

In the uploaded run JSON, in the mod's note next to `version`, `mods`, `health`:

    slay_my_stats_mod.logHealth

| key | meaning |
|---|---|
| `v` | schema version, 1 |
| `events` | events in the log when the run ended |
| `fightsStarted`, `fightsEnded` | fight start and end hooks seen (a quit-and-replayed fight counts again); a gap means a fight that never closed |
| `incompleteFights` | indexes (the `f` of the log lines) of fights that lost events, at most 50 |
| `lastFloor` | the run's floor when the last fight started |
| `hookFailures` | per hook name: `n`, `firstSeq` and `lastSeq` (sequence number of the last event logged before the failure), `firstFloor`, `first` (exception type and message, at most 160 characters). At most 30 hooks, then `(other)` |
| `ignoredPreview` | per hook name: calls skipped because the card belonged to nobody |
| `recorderFatal` | null, or the recorder failure (at most 300 characters) |
| `truncated` | the log hit its size cap |
| `skippedWhilePaused` | only when above 0: events skipped between a boundary failure and the next fight |

Healthy example (a few hundred bytes):

    "logHealth": {"v":1,"events":4120,"fightsStarted":9,"fightsEnded":9,"incompleteFights":[],"lastFloor":14,
      "hookFailures":{},"ignoredPreview":{"UpgradeChanged":31},"recorderFatal":null,"truncated":false}

With a failure:

    "logHealth": {"v":1,"events":2210,"fightsStarted":5,"fightsEnded":5,"incompleteFights":[3],"lastFloor":9,
      "hookFailures":{"CardDrawn":{"n":2,"firstSeq":1830,"lastSeq":1904,"firstFloor":7,
        "first":"NullReferenceException: Object reference not set to an instance of an object."}},
      "ignoredPreview":{},"recorderFatal":null,"truncated":false}

The block is built from counters kept apart from the log, so it is sent even when the log is empty or off. It is also
saved in the run's checkpoint, so a run quit and continued keeps what its earlier sessions lost. Runs recovered from an
older checkpoint, and runs from history, carry no `logHealth`.

`debug` still controls the separate `telemetry.health` self-checks (`RunHealth.cs`); this block does not depend on it.

Checked without the game by `dotnet run --project Probe -c Release -- loghealth`.
