"""Build SlayMyStatsCode/BotNet/botnet_manifest.json (version 2) from the spirenet ONNX export folders.

Adding a character later = rerun this script once its export exists:

    python tools/botnet_manifest.py --characters ironclad regent necrobinder

Per character it pins tok_params.bin, tok_params.json and the plain-C# engine's graph.json and weights.bin
(name, size, sha256; the latter two live in onnx_spike/managed/<character>/), the checkpoint version
(from tok_params.json) and the reset flags (from spirenet's models/manifest.json). The shared vocabulary and
catalog are pinned once, and must carry the vocab hash every checkpoint was trained with. The ONNX input
contract is kept from the existing manifest (it is a contract, not something to regenerate); every
character's model is not opened here, the mod's loader checks each model's inputs against it at load.
Export layout: Ironclad's files sit in the onnx_spike root (ironclad_v2.2.onnx, tok_params.*), every other
character's in onnx_spike/<character>/<character>_v2.2.onnx. Characters not listed keep the entry they have.
"""
import argparse
import hashlib
import json
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
MANIFEST = REPO / "SlayMyStatsCode" / "BotNet" / "botnet_manifest.json"
SPIKE = Path(r"E:\GitHub repos\slay-my-stats\local_data\sim_learn\spirenet\onnx_spike_v22")
MODELS = SPIKE / "models.json"   # reset flags and vocabulary hash per character
VOCAB = Path(r"E:\GitHub repos\spirenet\host\vocab")
RATINGS = Path(r"E:\GitHub repos\spirenet\py\configs\removal-ratings.json")   # the table the bot feeds on removal prompts (history slot 0)
MANAGED = "managed"   # onnx_spike/managed/<character>/{graph.json, weights.bin}: the plain-C# engine's files (spirenet convert.py)
ALL = ["ironclad", "silent", "defect", "regent", "necrobinder", "fool"]


def entry(path: Path) -> dict:
    data = path.read_bytes()
    return {"name": path.name, "bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()}


def character_dir(spike: Path, ch: str) -> Path:
    return spike if ch == "ironclad" else spike / ch


def build_character(spike: Path, ch: str, flags: dict[str, int]) -> dict:
    d = character_dir(spike, ch)
    files = {"tok_params": d / "tok_params.bin", "tok_json": d / "tok_params.json",
             "graph": spike / MANAGED / ch / "graph.json", "weights": spike / MANAGED / ch / "weights.bin"}
    for role, p in files.items():
        if not p.is_file():
            raise SystemExit(f"{ch}: {role} missing: {p}")
    tj = json.loads(files["tok_json"].read_text(encoding="utf-8"))
    return {
        "checkpoint_version": tj["checkpoint"]["version"],
        "reset_flags": flags[ch.upper()],
        **{role: entry(p) for role, p in files.items()},
    }


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--characters", nargs="+", default=None, help="characters to (re)build; default: those already in the manifest")
    ap.add_argument("--spike", type=Path, default=SPIKE)
    ap.add_argument("--vocab", type=Path, default=VOCAB)
    ap.add_argument("--ratings", type=Path, default=RATINGS)
    ap.add_argument("--models", type=Path, default=MODELS)
    ap.add_argument("--out", type=Path, default=MANIFEST)
    a = ap.parse_args()

    old = json.loads(a.out.read_text(encoding="utf-8")) if a.out.is_file() else {}
    chars = {k.lower(): v for k, v in old.get("characters", {}).items()} if old.get("version") == 2 else {}
    want = [c.lower() for c in (a.characters or list(chars))]
    bad = [c for c in want if c not in ALL]
    if bad or not want:
        raise SystemExit(f"characters: pick from {ALL}")
    kept = sorted(set(chars) - set(want))
    if kept and old.get("network") != "spirenet v2.2":
        raise SystemExit(f"the manifest is from {old.get('network')}; rebuild these too: {kept}")

    mm = json.loads(a.models.read_text(encoding="utf-8"))
    flags = {m["character"]: m["reset_flags"] for m in mm["models"]}
    vocab_hashes = {m["vocab_hash"] for m in mm["models"]}
    if len(vocab_hashes) != 1:
        raise SystemExit(f"checkpoints disagree on the vocab hash: {vocab_hashes}")

    for ch in want:
        chars[ch] = build_character(a.spike, ch, flags)
        print(f"{ch}: flags {chars[ch]['reset_flags']}, checkpoint {chars[ch]['checkpoint_version']}, graph {chars[ch]['graph']['bytes']} bytes")

    contract = {k: old[k] for k in ("onnx_inputs", "onnx_outputs") if k in old}
    if len(contract) != 2:
        raise SystemExit("the existing manifest carries the onnx_inputs/onnx_outputs contract; this script does not invent one")
    out = {
        "version": 2,
        "network": "spirenet v2.2",
        "vocab_hash": sorted(vocab_hashes)[0],
        "shared": {"vocab": entry(a.vocab / "vocab.json"), "catalog": entry(a.vocab / "catalog.json"), "removal_ratings": entry(a.ratings)},
        **contract,
        "characters": {c.upper(): chars[c] for c in ALL if c in chars},
    }
    a.out.write_text(json.dumps(out, indent=1) + "\n", encoding="utf-8")
    print(f"wrote {a.out}")


if __name__ == "__main__":
    main()
