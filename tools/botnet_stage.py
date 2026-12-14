"""Copy the botnet data files into the layout the mod reads, for a LOCAL install (never into the repo, never into the Workshop package).

    python tools/botnet_stage.py --dest "<game>\\mods\\SlayMyStats\\botnet"            # every character the manifest lists
    python tools/botnet_stage.py --dest ... --characters regent                      # only some

Layout written (names come from SlayMyStatsCode/BotNet/botnet_manifest.json):
    <dest>\\<character>\\tok_params.bin, tok_params.json, graph.json, weights.bin     (character in lower case)
    <dest>\\vocab\\vocab.json, catalog.json, removal-ratings.json

Every file is checked against the manifest's size and sha256 before and after the copy; a file that does not match stops the run, so what
is staged is exactly what the mod will accept. Sources use the same export layout as tools/botnet_manifest.py.
"""
import argparse
import hashlib
import json
import shutil
from pathlib import Path

from botnet_manifest import MANAGED, MANIFEST, RATINGS, SPIKE, VOCAB, character_dir


def check(path: Path, e: dict) -> None:
    data = path.read_bytes()
    if len(data) != e["bytes"] or hashlib.sha256(data).hexdigest() != e["sha256"]:
        raise SystemExit(f"{path} does not match the manifest ({e['name']}); rerun tools/botnet_manifest.py if the export changed")


def put(src: Path, dst: Path, e: dict) -> None:
    check(src, e)
    dst.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(src, dst)
    check(dst, e)
    print(f"  {dst}")


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--dest", type=Path, required=True, help="the botnet folder next to the mod's .dll")
    ap.add_argument("--characters", nargs="+", default=None)
    ap.add_argument("--spike", type=Path, default=SPIKE)
    ap.add_argument("--vocab", type=Path, default=VOCAB)
    ap.add_argument("--ratings", type=Path, default=RATINGS)
    ap.add_argument("--manifest", type=Path, default=MANIFEST)
    a = ap.parse_args()
    m = json.loads(a.manifest.read_text(encoding="utf-8"))
    chars = {k.lower(): v for k, v in m["characters"].items()}
    want = [c.lower() for c in (a.characters or chars)]
    missing = [c for c in want if c not in chars]
    if missing:
        raise SystemExit(f"not in the manifest: {missing}")
    for name, e in m["shared"].items():
        put(a.ratings if name == "removal_ratings" else a.vocab / e["name"], a.dest / "vocab" / e["name"], e)
    for ch in want:
        for role in ("tok_params", "tok_json", "graph", "weights"):
            e = chars[ch].get(role)
            if e is None:
                raise SystemExit(f"{ch}: the manifest pins no {role}; rerun tools/botnet_manifest.py")
            src = (a.spike / MANAGED / ch if role in ("graph", "weights") else character_dir(a.spike, ch)) / e["name"]
            put(src, a.dest / ch / e["name"], e)


if __name__ == "__main__":
    main()
