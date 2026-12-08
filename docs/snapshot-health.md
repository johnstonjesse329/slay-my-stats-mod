# Snapshot health in the uploaded run

The mod records which stats snapshot (and which advice, synergy and pick-model copies) a run was rated with, and
whether that snapshot could be trusted, so the site can compare it with its own. Code: `SnapshotHealth.cs`,
`PackStore.cs`, `RunHealth.cs`.

## Where it is

In the uploaded run JSON (`Uploader.Enqueue`), inside the mod's note, next to `version`, `mods`, `maps`, `help`:

    slay_my_stats_mod.version                  the mod version, always present when the note is
    slay_my_stats_mod.health.snapshot          the snapshot record (one object)

The note exists on runs the mod watched (not on runs backfilled from history). The record is taken when the run
starts (`SnapshotHealth.PinForRun`), so it is the snapshot the run was rated with, not what a later update fetched.
It is sent with "debug" on or off. (It is not in `telemetry.health`.)

## Keys of `health.snapshot` (all present except `override`; null when unknown)

| key | meaning |
|---|---|
| `source` | `downloaded`, `shipped` or `none` |
| `built` | the pack's build time, integer unix seconds (the pack's own `built`) |
| `id` | first 10 lowercase hex of SHA-256 of the pack file's bytes as stored (the gzip bytes, not the unpacked JSON); for a shipped pack the shipped gzip bytes. Same rule as the site's `mod/v1/pack.meta.json.gz` |
| `override` | host of a non-default `statsUrl`; the key is left out otherwise |
| `etag` | the site's ETag for the downloaded pack, at most 40 chars; null for a shipped one |
| `ageDays` | days between build time and now, 1 decimal |
| `healthy` | true when trusted |
| `why` | null when healthy, else `none`, `no-build-time`, `future-build-time`, `stale` (older than 2 days), `update-failed` |
| `lastUpdate` | `none` (no attempt recorded), `ok`, `failed` |
| `failed` | true when the last update failed |
| `kind` | failure kind of the last failed update: `offline`, `http`, `bad-data`, `override`; `none` otherwise |
| `status` | HTTP status when the failure was `http`, else 0 |
| `error` | at most 60 chars: kind, exception type name, host. No paths, names or addresses beyond the host |
| `failures` | updates failed in a row, kept across restarts in `cache/pack.health.json`; reset on success |
| `healed` | cache files renamed aside as unusable this session: `pack`, `advice`, `synergy` |
| `sources` | array of `{"w": what, "s": source, "v": version-or-id}` |

`sources` values:

| `w` | `s` | `v` |
|---|---|---|
| `snapshot` | `downloaded`, `shipped`, `none` | content id |
| `advice` | `pack-named`, `cached-older`, `built-in` | `<label>@<rev>` (label is the file name, or `built-in.<rev>`) |
| `synergy` | `cached`, `bundled`, `cached-older`, `bundled-older`, `none` | file name (`synergy.<hash>.json`) |
| `picks` | `downloaded`, `shipped`, `none` | `built:<unix seconds>` |

## Example (a 3-day-old shipped pack, nothing attempted yet)

    "slay_my_stats_mod": {
      "version": "0.0.9",
      "health": {"snapshot": {"source":"shipped","built":1796385600,"id":"0b29f32f5e","etag":null,"ageDays":3,
        "healthy":false,"why":"stale","lastUpdate":"none","failed":false,"kind":"none","status":0,"error":"",
        "failures":0,"healed":[],
        "sources":[{"w":"picks","s":"none","v":"-"},{"w":"synergy","s":"none","v":"-"},
                   {"w":"snapshot","s":"shipped","v":"0b29f32f5e"},{"w":"advice","s":"built-in","v":"built-in.12@12"}]}}}

With a failed update and a test address the same object has `"lastUpdate":"failed","failed":true,
"kind":"override","error":"offline HttpRequestException slay-my-stats.com","failures":4,"override":"127.0.0.1"`.
About 400-500 characters.

## Player-facing line

The top-bar stats tip starts with `Stats are from {yyyy-MM-dd}: update failed` while the snapshot is unhealthy and
has a usable build date. With no usable date (none, missing, or future build time) nothing is shown and only the log
says so. A second draft line, `The mod will try again by itself. Ratings may differ from the site until then.`, is
behind `SnapshotHealth.ShowRetryLine` (off) and not approved.

## Retry and repair

* The update runs at launch, and again at a run start when the last one failed and at least 30 minutes have passed
  (`PackStore.OnRunStart`), in the background, until one succeeds. A retry's download is taken up at the next run
  start, so a run keeps the snapshot and advice it began with.
* A cached pack, advice or synergy file that doesn't parse (or fails its hash) is renamed to `pack.json.gz.bad`,
  `advice.bad` or `synergy.bad` (only the newest of each kept); the shipped copy is used and the next update
  downloads a clean one.

## Developer pre-flight

`python tools/local_check.py --worktree <mod worktree>` lists config overrides, the cached and live snapshot dates,
the installed dll against the worktree's build and the advice revision; exit 1 when something is off.
