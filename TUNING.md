# Tuning log

What changed in each version of the mod, one block per version, newest first. It is for telling builds apart when
comparing runs: every uploaded run records the mod version, and every logged suggestion records the advice revision
(`rules`, from `data/advice.json` `rev`) and the scoring table (`model`) it was made with.

Rules for a change to the suggestions (code in `SlayMyStatsCode/` or `data/advice.json`):

- raise `rev` in `data/advice.json` by one, so suggestions are stamped with the rule set that made them;
- add the version's block here when it is pushed (`python tools/version.py push <branch>`).

Entries up to v0.0.10 were filled in from the commit history on 2026-12-06; all of them ran under advice rev 1.

## Unreleased (grid-values branch, 2026-12-12)

Advice rev 27. No new wording. A card grid (an event's "choose 2 cards") now gets the pick model's value per card: the tip shows each card's bars (0 for a barred, never-suggested or too-late card; 1 for the rest; 2 only for a card in the top picks the screen takes that is also at or above the model's "likely" cut; never 3) with the rules' reason beside it, scored cards first by take chance. The help log's grid entry gains `values` ({model, need, take, bars}, aligned with `options`). Reward and shop suggestions and every outline are unchanged.

## Unreleased (empty-bars branch, 2026-12-10)

Advice rev 26. No change to any suggestion or line: PickStore (in the advice fingerprint) now keeps its cache in the mod's ModStorage through ModFiles, so the rev and fingerprint moved.

Advice rev 25. No new wording. In the card tip, a row with no bars (too late, barred, a second copy of an owned costly Power) now shows the three-bar image with none lit.

## Unreleased (fool-arrow-balance branch, 2026-12-10)

Advice rev 25. No change to any suggestion or line: PickStore (in the advice fingerprint) now keeps its cache in the mod's ModStorage through ModFiles, so the rev and fingerprint moved.

Advice rev 24. Two new lines, approved by the owner as written (`ArrowBalanceShooterLine`, `ArrowBalanceFreeingLine` in `data/advice.json`).

- Fool "Arrow balance", owner-approved rule. Shooters are the cards with the game's `CardTag.Shoot` (`CardFacts.Shoot`, read from `CardModel.Tags`; the probe reads the tag from the decompiled class). Freeing power: 1 each for Recall, Uproot, Wrest and Quiver (`ArrowFreeingCards`), plus the hits of every non-shooter Attack divided by `ArrowHitsPerFree` (3): a Strike is 1 hit, a multi-hit card its `HitCount`, an X-cost Attack 1. Held copies count each. Compared in whole numbers, so a third is never rounded.
- A shooter whose pick would put the deck's shooters above the freeing power gets no suggestion: an unmarked row with the reason as its line, barred (help-log reason "arrow-balance", `CardReasons.ArrowOver`). Even is fine.
- A Recall, Uproot, Wrest or Quiver offered while the deck's shooters already exceed the freeing power gets a guess mark: a soft row, 2 bars at most through `Lean`, never green. At or under even nothing changes. Fool decks only.
- Exception (owner, 2026-12-10): a shooter that fills the open all-enemy need keeps its normal verdict past the Arrow line. It reads the existing need (`needs` holds the solves "multi" list entry, per act target 1, 2, 2), not a card name; of the 13 shooters only Rain Shot is on that list. Once the deck holds the act's all-enemy cards the rule applies again.
- Lines (owner-approved as written): "would make {0} cards that Shoot, more than ways to free your Arrow" and "{0} cards that Shoot in your deck and too few ways to free your Arrow".
- Probe `advice`: the hotsauce deck (3 shooters, freeing 4/3) offered Twin Shot (no suggestion) and Uproot (guess, never green); a deck at even unchanged; multi-hit counting; the 13 tagged cards. The older Arrow and melody tests read their catalogs without the tag (`readTags: false`) so they keep testing their own rules.

## Unreleased (stars-need-exempt branch, 2026-12-09)

Advice rev 23. No new wording: "strong pick for Stars" already existed.

- An open Stars need beats "only 1 card in your deck uses it", as the early-damage, all-enemy and Block needs already did. Owner, 2026-12-09, on Shining Strike unmarked with that line on a Regent deck whose Stars all came from starters: "Shining Strike should count as a Star source"; "Yes, exempt Stars". The one user (Falling Star, a starter) still counts: a starter that spends what a card makes is a real use ("You do need to use stars for it").

## Unreleased (starter-star-fix branch, 2026-12-09)

Advice rev 22. No new wording: "not enough Star makers in your deck" already existed.

- Starters are never the basis of a link. Owner, 2026-12-08: "Starter cards can count as synergy but they should not be the basis of correlations. Those come from added cards first." Then, 2026-12-09, Royal Gamble "synergizes with Venerate, Divine Right, Falling Star" and Child of the Stars "synergizes with Falling Star" on Regent decks whose Stars all came from starters: "I have no stars yet." `Synergy.Of` drops a link whose matches are all Basic cards or `StarterRelics`, for every offered card (before: only when the offered card was itself Basic). A starter is still named beside an added card in the same link. This replaces the 2026-12-02 call that a new card's link to a starter alone counts; by design Repeat Shot with only Song Bow, Master Planner with only Survivor, and Nail or Brace with only Foolish Shot lose their pairing.
- No exemption for the Fool's Arrow and Aim links to Foolish Shot and Song Bow (owner, 2026-12-09: "once that initial aim is used it's gone for the whole fight"). Replay of 22,924 screens (2,781 runs since 2026-10-08): suggested card changes on 724 (Fool 301, Regent 236), Skip suggested on 154 more, 690 rows lose green, no row gains a rule mark.
- `Synergy.StarStarved` applies to every Star-cost card, including one that also makes Stars (Royal Gamble: 5 to play, 9 back); the card itself is not counted as a maker.
- A row the rules leave unmarked as Star- or X-starved carries `CardReasons.Starved` and is barred (`CardJudge.WhyStarved`, help-log reason "starved"), so the pick model cannot lead with a card its own row says the deck can't fuel.
- Replays of both screens (the advice preview now prints the barred cards): Royal Gamble unmarked, line "not enough Star makers in your deck", barred "starved"; Child of the Stars unmarked, barred "unmet-job" (its Stars job has no non-starter maker). With Glow and Gather Light added, Royal Gamble is marked again.

## Unreleased (plenty-gated branch, 2026-12-08)

Advice rev 21. No new wording: every line shown already existed.

- Supersedes the "Only pairings go" bullet of the rev 19 block above. The deck-has-plenty verdicts now read only the sources the deck has earned; the few-partners verdicts keep the file's table. Verdicts that say a card has FEW partners ("barely used", which of its links exist, plans) still read the table the file gave, so taking a made tag off the deck's copy never lifts a mark or a warning (a replay of 3,966 recent runs, 22,924 reward screens, found Recall, Uproot and others newly pairing with the starter Foolish Shot because their own tag no longer counted as "used"). Verdicts that say the deck has a LOT of something ("enough" supply behind a pairing, the good-Block count, the real Block scalers named beside a Block-scaling payoff) read the deck's copy, so a source the deck has not earned (an unfed Heirloom Hammer, Storm without Power cards) is not plenty of its tag; the engine line and the Arrow-share warning keep reading the file's table (the offered card's own row; a Fool's Arrows). The code lists each input's table above `JudgeCards`. What does change is by design: a row that rested on a false source loses its bars or its pairing (Bulk Up, Storm, Synchronize, Lightning Rod, Heirloom Hammer), and a card whose pairing was shown through a false Strength source (Twin Shot with Rainbow Ring and no Power card, Fight Me) shows its real need and partners. Gunk Up with Bulk Up+ and Iteration held now shows both partners: rev 18 hid them because Tea of Discourtesy's status made Smokestack a need on the same screen and one screen shows one kind of mark.

## Unreleased (source-conditions branch, 2026-12-08)

Advice rev 19. No new wording: every line shown already existed.

- A tag a card or relic makes only counts once the deck meets what the effect needs. Owner, on Heirloom Hammer marked at 2 bars "synergizes with Pillar of Creation+" with no Colorless card in the deck: "Heirloom hammer entirely speculative with 0 colorless cards right now." The synergy table says Hammer makes creation; its game code copies a Colorless card in hand, so with none it makes nothing. Before, the tag paired with every card that wants creation, was a source for Pillar's creation requirement, and kept Hammer fed.
- New advice-file table `sourceConditions` (inside "solves", beside "conditions"): one row per (card or relic, made tag) of the synergy data, generated by `tools/gen_source_conditions.py`. Classes: `always`; `requires` (the requirement keys the jobs already use, plus the new `status`, `colorless` and `discard`); `unsupported` (waits on combat, enemy or party state nothing counts: kept); `never` (wrong for the item or gone after a fight or two: dropped). 47 `requires`, 22 `unsupported`, 7 `never`, 1814 `always`. A pair with no row (a newer synergy file) reads as `always`, as before.
- The deck decides which `requires` tags are on as a fixed point (`SourceGate`, run inside `JobGate.Effective`): start with none, switch one on when its requirement is met by the tags already on, repeat. A chain works, a ring with no independent source never starts, an item never meets its own requirement. Counting is the jobs' own (usable, non-starter deck cards and non-starter relics, the key's minimum or `ConditionMinSources`). Offered cards count as nothing for a requirement (as for the jobs); their own made tags are gated against the deck. The rules then read a copy of the synergy table with the unearned tags off (the table the file gave is never touched), so pairings, feeders, unfed, users and the job counters all agree; the hover tip's pairing line reads the same copy.
- Only pairings go. The verdicts that say a card has plenty behind it or little use ("enough", plans, supply, barely used, the engine line, the Arrow-share warning, the real Block scalers, the shared-Arrow lines) still read the table the file gave, so taking a made tag off the deck's copy never lifts a mark or a warning (a replay of 3,966 recent runs, 22,924 reward screens, found Recall, Uproot and others newly pairing with the starter Foolish Shot because their own tag no longer counted as "used"). What does change is by design: a row that rested on a false source loses its bars or its pairing (Bulk Up, Storm, Synchronize, Lightning Rod, Heirloom Hammer), and a card whose pairing was shown through a false Strength source (Twin Shot with Rainbow Ring and no Power card, Fight Me) shows its real need and partners.
- `colorless` counts deck cards of the colorless pool (the game's `VisualCardPool.IsColorless`, read into `CardFacts.Colorless`; the probe reads the card data's pool) and cards or relics that make the colorless tag. `status` counts makers of the status tag only (not curses).
- Rows that are not `always`, cards: Heirloom Hammer creation needs colorless; Compact creation needs status; Flak Cannon exhaust needs status; Ecstasy, Punch of Joy and Growth creation need sadness (the briefed Growth exhaust is not in the data; its tag is creation); All Is Well block scaling needs 3 sadness (as its job row); Arsenal Strength needs creation; Pillar of Creation block scaling needs creation; Rupture Strength needs HP loss; Feel No Pain block scaling needs exhaust; Shroud doom; Child of the Stars stars; Spirit of Ash ethereal; Song Path melody; Coolant orb; Synchronize's four focus tags orb; Storm's four lightning tags need Power cards; Devour Life Osty health needs souls; Soulbound creation needs souls; Bubble Bubble Poison needs poison; Molten Fist Vulnerable needs vulnerable; Corrosive Wave Poison needs a draw source; Epic Retrieval, Uproot, Wrest and Recall arrows and dislodge need impale. Relics: Burning Sticks creation needs exhaust; Bone Flute block scaling needs Osty attacks; Fertilizer Strength sadness; Mini Regent Strength stars; Galactic Dust block scaling stars; Regalite block scaling creation; Twine block scaling dislodge; Permafrost block scaling Power cards; Rainbow Ring Strength Power cards; Tough Bandages block scaling discard.
- `never`: Bulk Up's five "* slots" tags (it loses an Orb slot), Ember Tea's Strength and Tea of Discourtesy's status (gone after a fight or two). `unsupported`: Juggling, Knockout Blow, Go for the Eyes, Bone Shards, Sacrifice, Sneaky, Beacon of Hope, Concoct, Underworld, Monologue, Envenom, and the relics Hand Drill, Mighty Wings, Red Skull, Sling of Courage, Girya, Tormentous Collar, Reptile Trinket (its `sometimesMakes` drop stays).
- Probe `advice` (`SourceGateTest`): the guard (every pair of `Probe/synergy_pairs_fixture.json` has a row, no stale row, `sometimesMakes` agrees; with `SMST_SYNERGY_FILE` set it also reads that synergy file) and the screenshot case, own-requirement, chain, ring, unknown-pair, Bulk Up, raw-row and relic tests.

## v0.0.13 (2026-12-08)

Advice rev 18. Scoring table: prod's daily model at staging time, bundled.

- Same suggestions as v0.0.13-test.9: everything in the v0.0.13-test.1 block and the "Unreleased" blocks below (they shipped in test.8 and test.9).
- Card tip: space between the "Dmg taken" and "Turns" columns, without cutting off "Turns".
- Stale stats: the mod records which snapshot it rates on, retries a failed update, and shows one line when the stats are old because an update failed. With no address in a config file it uses the site's.
- Workshop change note: General tuning.

## Unreleased (reward-nobars branch, 2026-12-08)

- Owner, 2026-12-08: "No bars, no highlighting for sure" on a reward screen. A card reward with no suggestion (an event or other non-combat reward, which gets no model call) no longer paints the rules' white outlines, and a grid that takes one card (Brain Leech's Share Knowledge) is treated the same. Shops and grids that take 2 or more (Room Full of Cheese, Sealed Deck, Blitz Neow, Sea Glass) keep their white outlines (owner, 2026-12-05). The tip's text lines are unchanged.
- Red outlines (never suggested, late all-enemy) stay on those screens. Owner ruling, 2026-12-08: "Red stands for hell no like green should mean strong yes." `PickMarks.RedOnNoBarRewards` stays true; it is passed to `PickMarks.OutlineName` as a parameter and the probe tests both values.
- Help log: reward and pick-one grid entries with no suggestion log `mark` null where advice rev 18 logged "yellow". Advice rev 20 (merged onto v0.0.14-test.5, whose source-conditions change is rev 19).
- The outline decision is `PickMarks.OutlineName`, tested by the Probe `advice` self-test (every state, with and without a suggestion, pick-one or not, red cases).

## Unreleased (advice-identity branch, 2026-12-08)

- Advice rev bump rule: any change to a file in `AdviceIdentity.Files` (judging, marks, model, rules, shop, map and tip code, `data/advice.json`) needs a new `rev` in `data/advice.json` and a new (rev, fingerprint) line at the end of `AdviceIdentity.History`. `SlayMyStatsProbe adviceid` fails with "advice code changed: bump the advice rev and update the fingerprint" otherwise, and when the rev and the fingerprint do not change together. The fingerprint is `build` in each help-log entry beside `rules`, and `advice_rev` / `advice_build` are the last two columns of the replay TSV. Compare two replays or calls only when both match. Each log entry (`commit`) and replay row (`probe_commit`, last column) also carries the git commit the binary was built from, for looking up the code; it is never used to match. Builds that get installed or uploaded use `-p:RequireCleanCommit=true`.

## Unreleased (log-every-call branch, 2026-12-08)

No change to suggestions or to what is drawn.

- The help log records every card, shop and grid screen's call when the screen opens, with an `asked` flag (false until the question mark is clicked).

## Unreleased (conditional-job-cards branch, copies and owner-rule pairs, 2026-12-07)

Advice rev 17. No new wording: every line shown already existed.

- Too many copies bars the card from leading. The rules' "too many copies" verdict (held copies of the card at `CopiesPlenty` = 2, any card type, any upgrade level) is now a flag on the row (`CardReasons.ManyCopies`), and `CardJudge.Barred` bars a card that has it, except stacking scalers (`StackingScalers`) and a second copy of a `SecondCopyOk` card the rules left a mark for. Before, the row said "you already have 2" but the pick model could still lead with the card (owner, run 1796701325: 4 Pagestorm suggested, "seemed excessive").
- Per-card copy limits: `MaxCopies` in `data/advice.json` (read as the lower of its number and `CopiesPlenty`). Pagestorm 2, measured: winning runs of the past 2 months that held it ended with 1 copy in 15 runs and 2 in 2, never more (owner, 2026-12-07). A card at its limit gets the same verdict and line with the held count, whatever else marked it, and is barred.
- Owner-rule pairs lead. A green row that carries a relic pairing the owner ruled (`RelicFit`: Ice Cream with Borrowed Time, Ice Cream with energy cards; `ChemicalXFit`: Chemical X with X-cost cards) is flagged (`CardReasons.RelicPair`, the relic id). When the model's own suggestion is Skip, or a card below 3 bars with no such pairing, the paired card that is not barred and that the model rates highest becomes the suggestion at 2 bars, rules-led (tip as for any rules-led card: the card first with its reason, no share of winning runs). A model sure pick (3 bars) stands; the all-enemy hard rule keeps its place; the rising bar and the deck-size Skip do not stop it. Before, Borrowed Time with Ice Cream (floor 42) showed Skip above a green row.
- After barring, the next choice takes the bars of its own score (0.60 is 2 bars, 0.23 is 1), never the barred pick's; every card barred is Skip at 1 bar.
- Help log, each reward `call`: `path` ("model", "owner-rule", "barred-fallback"), `model_pick` and `model_bars` (the model's own call with no rules, no barring), `barred` (`[[index, reason]]`; reasons copies, unfed, too-late, barely-fed, unplayable, never, owned-power, no-costly, unmet-job) and, for the two other paths, `trigger` ("relic-pair.<relic id>" or "barred.<reason>"). The Probe help test fails when a call lacks a key.
- Probe `advice` replays the three Pagestorm screens of the run with 1, 2 and 3 held copies, the floor 42 screen with and without Ice Cream, and Chemical X, with the model's recorded calls (`Probe/CondJobsTest.cs`, excerpt of cards in `Probe/condjobs_fixture.json`).

## Unreleased (conditional-job-cards branch, enabler bar, 2026-12-07)

Advice rev 16. No new wording.

- `ConditionMinSources` goes from 2 to 1, measured: over 289 recent solo rated winning runs (2026-10-07 on), winners took the gated cards 6 in 100 with no enabler, 24 in 100 with one and 23 in 100 with two. A bar of 2 refused credit on 25 in 100 of winners' picks, a bar of 1 on 3 in 100 (`output/advice-review/enabler-threshold-study.md` in the site repo). Exhaust (`ExhaustSources` 3 / `ExhaustOthers` 2), sadness (3) and forge (1) keep their own numbers.
- The Fool's starter Foolish Shot makes shots and impale in the synergy table, so Archery and Honing are fed from the first fight (before: Archery and Honing were a pairing, now they fill the need). No row was reclassified: Cho Ready, Archery, Brace, Honing (Aim only boosts Arrow attacks), Ki Hop, Wrest (need an impaled enemy) and Song Path (Cho cards) read as gated in the game code.

## Unreleased (conditional-job-cards branch, enough-line fixes, 2026-12-07)

Advice rev 15. No shipped wording changes; one draft line added, off.

- A deck is "built around" a resource (`PlanPayoffs` = 2 payoffs) counting copies: 2 Pagestorm are 2 payoffs for Ethereal. Before, copies counted once, so an Ethereal card was called "enough" while the same screen marked Pagestorm green for Ethereal cards (owner: "WTF even?").
- Per-card payoffs (`PerCardPayoffs` in `data/advice.json`, each with its game file: Pagestorm, Spirit of Ash, Feel No Pain, Dark Embrace, Rage, Smokestack, Trash to Treasure): with one held, a card giving their tag is never "enough" (owner on Defy with Pagestorm and 2 Defy: "2 cards do what?"). The card then goes through the ordinary judging.
- DRAFT, off: `EnoughSourcesNamedLine` ("{0} {1} cards already feed {2}", words in `EnoughTagWords`), switched on by `UseEnoughNamedLine`. `EnoughSourcesLine` is unchanged. The Probe prints what the named line would say.
- An engine Power whose only trigger is one every starter deck has (`UniversalTriggers`: Block, Attacks, Strike cards) no longer says "N of your cards trigger it" (owner on Beacon of Hope: "of course I have block"). Silence only, no new wording.
- Cards whose whole effect lands on other players (`OthersOnly`: Beacon of Hope, Believe in You, Blaze, Concoct, Coordinate, Enrapture, Fade, Ignition) get no mark and no line at party size 1; the card advice now reads the party size.

## Unreleased (conditional-job-cards branch, 2026-12-07)

Advice rev 14. No new wording: the only line a gated card can show is the existing "not enough exhaust in your deck to turn it on".

- A card on a `solves` list is no longer credited with the job unconditionally. Every (card, list) pair now has a row in `solves.conditions` (`data/advice.json`), read from the game code: always, self (the card meets its own condition), requires (the deck must supply a key), unsupported (a combat-state or enemy condition nothing counts, not gated). Forgotten Ritual in a deck with no exhaust no longer gets the energy job, so it has no bars (Reported: Ironclad act 2, marked 2 bars with "5 of your cards cost 2 or more").
- An unmet job is taken off every route to a mark (needs, strong, costly, the hard rules, the shop rules, the model-guess path, Synergy pairings). A card with no other reason has no bars and cannot be the suggestion; the exhaust payoffs show the existing few-exhaust line, every other unmet key shows no line.
- Sources are counted over other usable deck cards (the card itself never counts, Basic cards only when the synergy table says they do it, a card with its own unmet requirement counts for nothing). Exhaust reuses `ExhaustSources` / `ExhaustOthers`; every other key needs `ConditionMinSources` = 2 cards (draft heuristic for the owner, not measured), or the row's own `min`.
- Shops: an affordable offered enabler that is marked on its own can turn a gated card on through the existing pair pass. A card reward (pick one) never lets an offered card enable another.
- Guard: the Probe `advice` self-test fails when a (card, list) pair has no row, a row names a key with no counter, or a card in the conditions is not on that list any more.

## Unreleased (shop-advice-gaps branch, 2026-12-07)

Advice rev 13. No new wording: every line shown is an existing one.

- New job "cuts enemy damage" (`solves.weaken` in `data/advice.json`, 28 cards, read from the game code: Weak applied to enemies, or enemy Strength loss). It can fill an open Block need (the existing "short on Block cards" line) but never counts as a Block card, so it does not close that need for the next card. Trigger: Enfeebling Touch not marked in a shop with a Block-short deck (owner's screen).
- Shop screens read each card's real cost (`MerchantEntry.Cost`, sale already taken off) and the player's gold: the marked buys, cards and the removal line, are the affordable combination with the highest benefit (need 3, strong 2, pairing 1, removal 2; ties to the lower cost). A sale alone never marks a card. A card the player cannot pay for gets no mark and no line.
- Two offered cards that link are a pair: when one is marked on its own merits and both fit the gold, the other gets the existing "synergizes with" mark. Card rewards (pick one) are unchanged.
- A card that costs more energy than the player has each turn (relics included) gets no mark and can never be the suggestion, unless the deck already holds energy that pays the difference in one turn (Borrowed Time's extra cost counted); X-cost, 0-cost and cards whose cost falls in combat (`sets.CostFalls`) are exempt. Owner on Bury (cost 4, 3 energy), marked "strong pick for early damage": "Impossible to play without energy". In a shop an offered energy card marked on its own merits makes it playable.
- The help log entry of each suggestion screen now records the party size (`party`). No score changes with it.
## Unreleased (map-elite-warnings branch, 2026-12-07)

Advice rev 13.

- Map elite outlines: an elite is outlined only when some path from where the player stands reaches it with no rest site before it, in the colour of the current health band (Low red, Risky yellow, Fine none); no easing for a rest site. An elite with a rest site first on every path is not outlined; an elite behind another elite with no rest between stays outlined; a mix of paths keeps the band colour. Before, an elite with a rest site first on any path was eased one step, so a map at act 2 start showed 8 elites outlined (1 red, 7 yellow), including ones 12 floors away. On that map the outlines are now 6 elites at Low (red) and 6 at Risky (yellow), 0 at Fine. Routes, the dangerous-step rule, shop routes and the tip's words are unchanged (the "elites ahead have a rest site before them" count still counts a rest on any path).
- Help log: a map entry also records hp, maxHp, band and eliteChecks (per reachable elite: row, col, restFree, restAny, tint), so a warning can be checked against why it was or wasn't drawn.
- Help log fix: "taken" on a map entry is filled only by a move to one of its options. The act's opening point (visited by the game before the first real move) had been recorded as taken when the map was asked about at the start of an act.

## Unreleased (fed-multihit-strength branch, 2026-12-07)

Advice rev 12.

- The multi-hit Attack with a permanent Strength source exception (keeps a pairing green past act 1) now counts Strength relics (Toasty Mittens), and counts an Attack with the game's CalculatedHits var as multi-hit when the deck feeds it well (FeedersNeeded). Owner on Rhythm Strike in act 3 with 7 Melody cards and Toasty Mittens: "undervalued here too I think". Counter-evidence kept in view: winning Fool runs took Rhythm Strike with 5+ Melody cards 3 of 15 in act 2 and 2 of 19 in act 3; the late bar is unchanged, so this is a row mark and reason, not a suggestion.

## Unreleased (block-need-not-barely-used branch, 2026-12-07)

Advice rev 11.

- Display: the card tip's "This act" row shows bars from the act's first fight, as the top bar does (owner screenshots, 2026-12-07: top bar graded Act 2 on 2 fights while the card tip said too few fights). The nudge line still waits for 3 fights.
- A card that fills an open Block need is no longer demoted to "only 1 card in your deck uses it" (BarelyUsed): its own Block is the reason, as for the early-damage and all-enemy needs. Owner: "Why jest and not cho" (Act 2, deck short on Block, Cho Barbs unmarked because only Wah Blast uses a Cho Melody, Jest suggested). Winning solo Fool runs, last 2 months, fight rewards: Cho Barbs taken 33 of 57 in Act 1, 20 of 58 in Act 2, 11 of 43 in Act 3; Jest 9 of 81, 11 of 60, 6 of 56; on the 27 screens offering both, Cho Barbs 10, Jest 2.

## Unreleased (tip-act-bars branch, 2026-12-07)

Display only; advice rev stays 10 (the rule at the top of this file is about the suggestions, and no suggestion, mark or confidence changes; only the tip's wording and the nudge line below).

- The top-bar tip and the card tip's "?" now share one block (`ActReadingTip.Block`): a table `Dmg taken | Turns` with a "This act" row and a "Last 3 fights" row of bars (the number is `ActReadingRecentFights` in `data/advice.json` `numbers`). Owner: "should show the bars next to Dmg taken and Turns and model that exactly in the ? for the suggestions". Under 3 act fights the act row shows dashes. The old `ActReadingLine` and `ActReadingFewLine` lines are gone; DRAFT labels `ActReadingActLabel` "This act" and `ActReadingRecentLabel` "Last {0} fights" await the owner.
- The nudge line (`ActRunningLongLine` / `ActMoreHpLostLine`, wording unchanged) looks at the run's last 3 fights too (owner: "looking at the trailing 3 fights to see if we've already addressed the deck's issue"): a side graded level or ahead over the last 3 gets no nudge; the last 3 never start a nudge the act did not.

## Unreleased (advice-fool-screen-fixes branch, 2026-12-07)

Advice rev 10. Evidence: winning solo Fool runs, last 2 months, 153 runs, v0.113-v0.114, ordinary fight rewards; about 29 in 100 offered cards are taken in Act 1.

- All-enemy need is never soft with no all-enemy card held (`SolveLists.Soft` takes the held count; soft needs 1 or more held). Act 1 below Ascension 8 used to call it a look-at-it need whatever the deck held. Wah Sweep in Act 1, A0-7: taken 12 of 32 with none held, 2 of 15 with one held. Note: act 1's target is 1, so with one held the need is closed anyway; the soft state no longer shows in act 1. The end of the need at Decimillipede / Act 3 is unchanged.
- Ki Whip is marked in Act 1 as a first copy on its own rule (set `EarlyEnergy`, DRAFT line `EarlyEnergyLine` "2 energy next turn for 1 now", awaiting the owner), even with fewer than 3 costly cards; it is not on the early-attack list and counts toward no total. Outside Act 1 or with a copy held, nothing changes. Ki Whip in Act 1 with under 3 costly cards: taken 29 of 71; floors up to 6 with none: 17 of 35; Acts 2 and 3: 18 and 23 in 100.
- Deep Stretch fills no Block need once the deck and relics hold 2 Stretch givers (set `StretchSurplus`, number `StretchGiversEnough` 2, DRAFT line `StretchEnoughLine` "You already have Stretch from {0}", awaiting the owner). The line shows only on a row left unmarked; any other need (draw) keeps the mark. Hidden Roots, Bounce and Blossom Shot are unaffected. Deep Stretch: taken 19 of 111 with no giver held, 1 of 19 with one, 0 of 1 with two. Threshold 2 is the owner's case (2026-12-07: "Why deep stretch when I already have hidden roots AND bounce?"); provisional.

## Unreleased (lullaby-all-melodies branch, 2026-12-07)

Advice rev 10.

- Lullaby needs a Wah, a Cho and a Ki card in the same turn (game: `LullabyPower`), so it is fed by the smallest of those three counts in the deck, not by every Melody card. None on one side: no mark (Unfed); one: barely fed (2 bars, never the suggestion, no Block-need credit). It uses the ordinary feeder bars, not the lower Power ones. Listed in `data/advice.json` `MelodyAllSides`.

## Unreleased (advice-guess-display branch, 2026-12-07)

Advice rev 9. Owner: "some players are turning their brain off... they feel like any level of confidence we project must mean it's the right call", and "Ideally the deck is set up by the middle of act 2 more or less and we need much better reasons to take things at that point."

- Glow only when sure: a 2-bar card suggestion no longer glows (the help log's `mark` for it is null; `call` is unchanged), and a 2-bar Skip no longer lights the Skip button, nor does the rules-only "Skip is good". 3 bars still glows green. Shop and card-grid outlines are as before.
- Act reading in the tip, on any reward screen that is not a 3-bar call: a table with this act's Dmg taken and Turns against winners as bars, and, when a side is behind, one line naming it (the worse one if both). Under 3 fights with a winners' figure in the act: dashes instead of bars, never the previous act's reading. DRAFT wording in `data/advice.json` `lines` (ActReadingActLabel, ActReadingRecentLabel, ActRunningLongLine, ActMoreHpLostLine), awaiting the owner. Superseded by the 2026-12-07 tip-act-bars block below.
- Rising bar (`LateBar`, switch in `data/advice.json`; `LateBarSecondHalf` 0.5): stage 1 = second half of Act 2's map rows, stage 2 = Act 3; stage 1 counts as 2 once the deck holds the size-guide cards (`SkipDeckSizeAct2`). From stage 1 on only a sure card (3 bars) or a Skip is ever the suggestion: every 2-bar card, rules-led ones included, drops to 1 bar ("No clear pick here."), logged as `call.rule` "late-bar", whatever the rules say about it; the rules no longer take over from a model Skip or a 1-bar call. One exception: a card that fills an open all-enemy need still leads. 3-bar picks, Skip suggestions (model and size-skip) and 1-bar calls are never changed. Why: a replay of 477 OP winning runs showed strong runs took a 2-bar card 35 in 100 times in late Act 2 and 26 in Act 3 (3-bar: 75 and 60), and the 2-bar cards the old "rules back it" test kept were taken less often (30, 15) than the ones it dropped (45, 43).
- All-enemy need ends at Decimillipede (`AllEnemyNeedEnds` switch and `AllEnemyUntilEncounter` id `ENCOUNTER.DECIMILLIPEDE_ELITE` in `data/advice.json`). Owner: "Take it before the first elite in act 2 ideally or before decimillipede at the latest. After that, don't bother. You're fine or already dead." and "I said before the decimillipede if possible." The open all-enemy need (deck holds too few all-enemy cards for the act) marks a card, may lead and is exempt from the late bar through Act 1 and through Act 2 until that fight is behind the player; another Act 2 elite does not end it. After it, and in all of Act 3, the need alone is no reason: the card loses that need (a card with another reason keeps it, judged on it as usual; the late bar applies). The red "too late" for an all-enemy-only card is unchanged. An unknown fact (not in a run) or the switch false: as before. Why: on 477 OP winning runs a card suggested only for this need was taken 19 in 100 in late Act 2 and 4 in 100 in Act 3.

## v0.0.13-test.1 (2026-12-06)

Advice rev 8.

- Grand Finale is never suggested (owner: too difficult to play); it had been marked as an all-enemy need filler.

## v0.0.12 (2026-12-06)

Advice rev 7. Scoring table: prod's daily model at staging time, bundled.

- Same suggestions as v0.0.12-test.5: everything in the test.1 to test.5 blocks below.
- Workshop change note: General tuning.

## v0.0.12-test.5 (2026-12-06)

Advice rev 7.

- An open all-enemy need is not downgraded by "only 1 card uses it" or by the shared-Arrow line.
- Feeders scale with deck size: a Sly card wants one discard source per 10 cards (2 at least); a Power payoff wants one maker per 10 cards (1 at least).
- X-cost cards that scale with a stat (Repeat Shot with Aim; Eradicate, Heavenly Drill, Skewer, Volley, Whirlwind with Strength; Tempest, Multi-Cast with Focus) pass on that stat's makers or on energy, whichever is better.
- With Chemical X held, every X-cost card pairs with it.
- A second Mythic Form is a soft 2-bar pick when the deck has an energy source.
- From Act 2 a card the deck already holds one of keeps the mark it earns; a third copy stays unmarked.
- Deck-size Skip: at 25 cards in Act 2 or 31 in Act 3, with no open Block or turns gap, Skip (2 bars) beats a 2-bar pick or a pairing-only green. Off when recent fights give no reading.
- Rows that had no text get a reason line (third copy, X cost short on energy, Star shortfall, owned Power, enough sources).
- The help log records which rule made the final call (`call.rule`, e.g. size-skip).

## v0.0.12-test.4 (2026-12-06)

Advice rev 6.

- The Wah and Cho short tips now wait until the deck also holds 2 cards that pay off Melodies (was: any deck with 2 Melody cards).

## v0.0.12-test.3 (2026-12-06)

Advice rev 5.

- Melody decks (2 or more Wah, Cho or Ki cards held): an offered Wah card is a soft pick, never too late, while fewer than 5 Wah cards are held; the same for a Cho card under 4 Cho cards. Not when the other side (Block for Wah, damage for Cho) is the deck's only open gap. A green it earns otherwise is kept.
- A third Melody damage payoff (Violent Chord, Rhythm Strike, Melodic Shot, Coda, Steady Cadence) gets no mark and is a 2-bar pick at most, unless it fills an open all-enemy, Block or early damage need.

## v0.0.12-test.2 (2026-12-06)

Advice rev 4.

- Arrow cards are capped: an offered one gets no mark and is a 2-bar pick at most once the deck holds 3 cards that Shoot, 2 that Dislodge, 2 Aim cards, 2 that need an Impaled enemy, or 7 Arrow cards in all. Not capped: a card that fills an open all-enemy, Block or early damage need, or a Melody payoff in a deck with 2 Melody makers.
- Modded is an Orb slot card like Capacitor, and slot cards count from 3 Orb cards in the deck (was 4).

## v0.0.12-test.1 (2026-12-06)

Advice rev 3.

- A Sly card with one discard source held reads as barely fed and is a 2-bar pick at most; it takes two sources to lean green or be a sure pick. No source held and Sly Powers are unchanged.

## v0.0.11 (2026-12-06)

Advice rev 2. Scoring table: built 1796256000 (374 winning runs), bundled.

- Advice revision raised to 2, so the built-in rules win over the site's older rev 1 file.
- Same suggestions as v0.0.10-test.25.

## v0.0.10 (2026-12-06)

- Workshop change note for v0.0.10 (owner-approved)

## v0.0.10-test.25 (2026-12-06)

- The all-enemy need stands in every act until the deck holds one, and leads over a best guess; Rain Shot is an all-enemy card

## v0.0.10-test.24 (2026-12-06)

- With Pael's Wing, a Skip suggestion lights and names Sacrifice

## v0.0.10-test.23 (2026-12-06)

- A barely fed Power is never the suggestion; a listed Block scaler that waits on the deck fills no Block need

## v0.0.10-test.22 (2026-12-06)

- Probe replay: record the rules' raw states, barred cards and the rules-alone display per screen
- From what strong winning runs took: later 'enough Block', no second-copy warning or Attack pairing green from act 2
- One confidence scale: the rules feed the bars, green is only for sure, red only for never-suggest cards
- All-enemy Attacks that are not multi-hit: no mark from the need alone in act 2, too late and red in act 3

## v0.0.10-test.21 (2026-12-05)

- No 'enough Block' line in Act 1; a 1-bar guess no longer glows
- Danse Macabre: no mark and a line when the deck has fewer than 3 cards costing 2 or more
- Keep the rules' greens where the pick model has no suggestion
- A card the rules call unfed is never the suggestion
- A card the rules call too late is never the suggestion
- No clear pick from the model: a card the rules mark green shows as the rules show it
- A card that gains Block, energy or draw is never called speculative
- A Skip suggestion gives way to a card the rules mark green

## v0.0.10-test.20 (2026-12-05)

- Never suggest an owned 3-cost Power or a never-suggested card; show power: keys without the prefix

## v0.0.10-test.19 (2026-12-05)

- Show one row per option in the card suggestion tip

## v0.0.10-test.18 (2026-12-05)

- Log the site's result for each upload; stop sending a colon in the advice label

## v0.0.10-test.17 (2026-12-05)

- Act 3: a card nothing feeds says so; Hand of Greed is too late only from act 3

## v0.0.10-test.16 (2026-12-05)

- Path hints: name no red route when only the green one is drawn

## v0.0.10-test.15 (2026-12-05)

- Best-guess Skip lights the Skip button up: a white tint showed nothing

## v0.0.10-test.14 (2026-12-05)

- Best-guess suggestion glows white, not gold

## v0.0.10-test.13 (2026-12-05)

- Cap Skip suggestions at 2 bars: Skip never shows as sure

## v0.0.10-test.12 (2026-12-05)

- Shop: no card removal suggestion unless the player can pay for it now

## v0.0.10-test.11 (2026-12-05)

- Shop: no suggestion on a card the player can't afford

## v0.0.10-test.10 (2026-12-05)

- Show the pick suggestion by highlighting the card, not by bars beside it

## v0.0.10-test.9 (2026-12-05)

- Don't say the deck has enough Block cards while it is under the Block target

## v0.0.10-test.8 (2026-12-05)

- Show the pick suggestion where it can be seen, and lead the tip with it

## v0.0.10-test.7 (2026-12-05)

- Replay: per-run rating and per-card reasons columns
- Draft: pick model read from a downloaded file, with a parity command
- Draft: pick model download, data-green marks composed with the rules, replay --picks
- Draft: one suggestion per combat reward screen with 1-3 confidence bars, recorded in the help log as call
- Skip below the sure tier needs a 0.15 margin over the best card

## v0.0.10-test.6 (2026-12-05)

- Never suggest The Gambit or Panic Button
- Read card-suggestion data from an advice file, built in and downloadable

## v0.0.10-test.5 (2026-12-03)

- Rhythm Strike is early damage, not damage scaling

## v0.0.10-test.4 (2026-12-03)

- Shoot cards' shared-Arrow line approved by the owner

## v0.0.10-test.3 (2026-12-03)

- Yellow for a second Shoot card that shares the Fool's one Arrow

## v0.0.10-test.2 (2026-12-03)

- Shoot cards are never unfed: every Fool fight starts with an Arrow

## v0.0.10-test.1 (2026-12-03)

- Drop plain-Block need; Cho Chorus needs enough Wah/Ki cards
- Ki Chant with Cho Chorus held is yellow until enough Wah/Ki cards

- 2026-12-07: Ice Cream (unspent energy carries over, IceCream.cs) held: an X-cost card is never short of energy and no card is too costly to play (set EnergyCarries). Owner, on an X-cost row: "Icecream means this card is always" good.
- 2026-12-07: relic pairs (RelicPairs): Ice Cream held makes Borrowed Time a green pairing pick ("synergizes with Ice Cream"); the energy carries over to the next turn, when the extra cost is gone.
- 2026-12-07: every energy card whose condition the deck meets pairs with a held energy-carrying relic (Ice Cream), owner: "anything that grants energy likes icecream since it makes energy carry between turns".
- 2026-12-07: starter items (Basic cards, Starter-rarity relics incl. upgraded forms; set StarterRelics) never count as a source for a conditional card (owner: "Starter items should not count as a synergy - or not at that threshold anyway").
