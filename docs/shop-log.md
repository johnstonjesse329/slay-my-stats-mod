# Shop log (`slay_my_stats_mod.shops`)

What every player's shop showed and what was bought there. Sent with the run from mod v0.0.23. A run with no shop has no
`shops` key, and older runs never have it. Real example: [shop-log-example.json](shop-log-example.json).

One entry per floor and player:

| Field | Meaning |
| --- | --- |
| `floor` | 1-based position in `map_point_history`, counted across acts |
| `seat` | Index in the run's `players` list |
| `gold` | Gold held on arriving at the shelf |
| `shelf` | `[slot, id, price]` rows as the shop opened. A fourth value `1` means on sale |
| `buys` | Purchases in order (below) |
| `moves` | Optional. Gold changes that were not a purchase, as `[number of buys before it, gold held after it]` |
| `gap` | Optional, `true`. Something was missed: do not trust this entry's gold or shelf chain |

One `buys` item:

| Field | Meaning |
| --- | --- |
| `slot`, `id` | What was bought |
| `price` | Price shown before buying. `0` when the game charged nothing |
| `gold`, `after` | Gold before and after |
| `set` | Shelf rows that are new or changed after this purchase (restock, new price) |
| `gone` | Slots now empty |
| `during` | Optional. Gold held after each change while the purchase was under way, the payment left out |

- Ids are `CARD.X`, `RELIC.X`, `POTION.X`, `CARD_REMOVAL` or `BLITZ.<class name>`.
- `slot` is the shop's own number for that place. It stays the same when the place restocks.
- To get the shelf at any point, start from `shelf`, then apply each buy's `set` and `gone` in order.
- Gold adds up: `after` = `gold` + gains in `during` - `price`.
- Limits: 100 entries per run, 40 buys and 40 moves per entry.
- A run too large to upload is sent without `shops` and `chests`.

A restock (`set`), from a simulated run:

```json
{"slot": 0, "id": "CARD.IRON_WAVE", "price": 19, "gold": 2099, "after": 2080, "set": [[0, "CARD.BREAKTHROUGH", 20]], "gone": []}
```

Gold gained during a purchase (`during`): 2099 rose to 2114, then 37 was paid.

```json
{"slot": 0, "id": "CARD.STOMP", "price": 37, "gold": 2099, "after": 2077, "set": [], "gone": [0], "during": [2114]}
```

## The example and test uploads

The example is the `shops` block of one simulated two-player run (two shop floors, both players), copied unchanged. The
starting gold is high on purpose.

That run was uploaded twice to the gamma test player `uploadchecktest` as a test: run id `1798648459`, upload ids
`dZcj-Bwc5IpjP5Xl` and `fgnpTtLmNafz2WTf`. It is not a real run.

Not yet seen in a game: the Fake Merchant and Blitz entries.
