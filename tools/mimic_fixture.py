"""Writes the mimic's shipped data and its parity fixture from a frozen training folder (a local test option).

    python tools/mimic_fixture.py <spirenet py dir> <mimic folder with frozen_v1 and screens_<char>.jsonl>

- data/mimic.json: the cuts, the job lists the features read and each character's feature names and weights, the
  numbers exactly as the training run wrote them.
- Probe/fixtures/mimic_parity.jsonl.gz: the first 150 screens per character, with the reference scorer's answer
  (probs, choice, p), so the C# scorer can be checked against it (Probe test "mimic").
"""
from __future__ import annotations

import gzip
import json
import sys
from pathlib import Path

ROW_FIELDS = ("act", "floor", "hp", "max_hp", "gold", "cards", "upg", "deck", "relics", "screen", "n_fights",
              "take", "skipChance", "states", "sugg")
PER_CHARACTER = 150


def main(spirenet_py: str, folder: str) -> None:
    sys.path.insert(0, spirenet_py)
    from spire.smst_mimic import Mimic  # noqa: PLC0415

    root = Path(__file__).resolve().parent.parent
    frozen = Path(folder) / "frozen_v1"
    mimic = Mimic(frozen)

    solves = json.loads((frozen / "solves.json").read_text(encoding="utf-8"))
    data = {
        "cuts": json.loads((frozen / "cuts.json").read_text(encoding="utf-8")),
        "solves": {k: v for k, v in solves.items() if isinstance(v, list)},
        "chars": {},
    }
    for cut_char in data["cuts"]:
        t = json.loads((frozen / f"logit_{cut_char.lower()}.json").read_text(encoding="utf-8"))
        data["chars"][cut_char.upper()] = {"features": t["features"], "weights": t["weights"]}
    (root / "data" / "mimic.json").write_bytes((json.dumps(data, separators=(",", ":")) + "\n").encode("utf-8"))

    lines = []
    for ch in data["chars"]:
        n = 0
        with open(Path(folder) / f"screens_{ch.lower()}.jsonl", encoding="utf-8") as f:
            for raw in f:
                if n >= PER_CHARACTER:
                    break
                r = json.loads(raw)
                choice, p, probs = mimic.pick(ch, r)
                row = {k: r.get(k) for k in ROW_FIELDS}
                lines.append(json.dumps({"character": ch, "row": row, "probs": probs, "choice": choice, "p": p,
                                         "cut": mimic.cut(ch)}))
                n += 1
    out = root / "Probe" / "fixtures" / "mimic_parity.jsonl.gz"
    with gzip.GzipFile(out, "wb", mtime=0) as z:
        z.write(("\n".join(lines) + "\n").encode("utf-8"))
    print(f"wrote data/mimic.json and {out.name}: {len(lines)} screens")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    main(sys.argv[1], sys.argv[2])
