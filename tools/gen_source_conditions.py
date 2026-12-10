"""Writes the "sourceConditions" table of data/advice.json and the pair fixture the Probe guard reads.

Usage:  python tools/gen_source_conditions.py <synergy.json, unzipped>

For every (card or relic, made tag) in the synergy file (a card's tags are the union over its plain row, both upgrade
variants and every Mad Science roll) there is one row. The ones that are not "always" are the OVERRIDES below, read off
the game's card and relic code (what the effect needs before it makes the tag). Everything else is "always", generated
here, never typed by hand. Run it again when the synergy file gains a pair; the Probe `advice` group fails until you do.

Classes: always | requires (the listed requirementKeys, counted over the deck as JobGate counts them) | unsupported (waits on
combat, enemy or party state that nothing counts, so the tag is kept) | never (the tag is wrong for this item: dropped).
It also writes Probe/synergy_pairs_fixture.json: the same pairs, so the guard runs without the downloaded file.
"""
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
ADVICE = ROOT / "data" / "advice.json"
FIXTURE = ROOT / "Probe" / "synergy_pairs_fixture.json"

ORB_FOCUS = ["dark focus", "frost focus", "glass focus", "lightning focus"]
STORM = ["lightning", "lightning evoke", "lightning passive", "orb count"]
ARROWS = ["arrows", "dislodge"]


def need(key, minimum=None):
    return {"key": key, **({"min": minimum} if minimum else {})}


# (item, tags) -> requirement list
REQUIRES = {
    "CARD.HEIRLOOM_HAMMER": {"creation": [need("colorless")]},
    "CARD.COMPACT": {"creation": [need("status")]},
    "CARD.FLAK_CANNON": {"exhaust": [need("status")]},
    "CARD.ECSTASY": {"creation": [need("sadness")]},
    "CARD.PUNCH_OF_JOY": {"creation": [need("sadness")]},
    "CARD.GROWTH": {"creation": [need("sadness")]},
    "CARD.ALL_IS_WELL": {"block scaling": [need("sadness", 3)]},
    "CARD.ARSENAL": {"power:Strength": [need("creation")]},
    "CARD.PILLAR_OF_CREATION": {"block scaling": [need("creation")]},
    "CARD.RUPTURE": {"power:Strength": [need("hpLoss")]},
    "CARD.FEEL_NO_PAIN": {"block scaling": [need("exhaustSource")]},
    "CARD.SHROUD": {"block scaling": [need("doom")]},
    "CARD.CHILD_OF_THE_STARS": {"block scaling": [need("stars")]},
    "CARD.SPIRIT_OF_ASH": {"block scaling": [need("ethereal")]},
    "CARD.SONG_PATH": {"block scaling": [need("melody")]},
    "CARD.COOLANT": {"block scaling": [need("orb")]},
    "CARD.SYNCHRONIZE": {t: [need("orb")] for t in ORB_FOCUS},
    "CARD.STORM": {t: [need("powerCards")] for t in STORM},
    "CARD.DEVOUR_LIFE": {"Osty health": [need("souls")]},
    "CARD.SOULBOUND": {"creation": [need("souls")]},
    "CARD.BUBBLE_BUBBLE": {"power:Poison": [need("poison")]},
    "CARD.MOLTEN_FIST": {"power:Vulnerable": [need("vulnerable")]},
    "CARD.CORROSIVE_WAVE": {"power:Poison": [need("drawSource")]},
    "CARD.EPIC_RETRIEVAL": {t: [need("impale")] for t in ARROWS},
    "CARD.UPROOT": {t: [need("impale")] for t in ARROWS},
    "CARD.WREST": {t: [need("impale")] for t in ARROWS},
    "CARD.RECALL": {t: [need("impale")] for t in ARROWS},
    "RELIC.BURNING_STICKS": {"creation": [need("exhaustSource")]},
    "RELIC.BONE_FLUTE": {"block scaling": [need("ostyAttacks")]},
    "RELIC.FERTILIZER": {"power:Strength": [need("sadness")]},
    "RELIC.MINI_REGENT": {"power:Strength": [need("stars")]},
    "RELIC.GALACTIC_DUST": {"block scaling": [need("stars")]},
    "RELIC.REGALITE": {"block scaling": [need("creation")]},
    "RELIC.TWINE": {"block scaling": [need("dislodge")]},
    "RELIC.PERMAFROST": {"block scaling": [need("powerCards")]},
    "RELIC.RAINBOW_RING": {"power:Strength": [need("powerCards")]},
    "RELIC.TOUGH_BANDAGES": {"block scaling": [need("discard")]},
}

UNSUPPORTED = {
    "CARD.JUGGLING": ["creation"],
    "CARD.KNOCKOUT_BLOW": ["star gain", "stars"],
    "CARD.GO_FOR_THE_EYES": ["power:Weak"],
    "CARD.BONE_SHARDS": ["block scaling", "card Block"],
    "CARD.SACRIFICE": ["block scaling", "card Block"],
    "CARD.SNEAKY": ["block scaling"],
    "CARD.BEACON_OF_HOPE": ["block scaling"],
    "CARD.CONCOCT": ["power:Poison"],
    "CARD.UNDERWORLD": ["Doom application", "power:Doom"],
    "CARD.MONOLOGUE": ["power:Strength"],
    "CARD.ENVENOM": ["power:Poison"],
    "RELIC.HAND_DRILL": ["power:Vulnerable"],
    "RELIC.MIGHTY_WINGS": ["power:Strength"],
    "RELIC.RED_SKULL": ["power:Strength"],
    "RELIC.SLING_OF_COURAGE": ["power:Strength"],
    "RELIC.GIRYA": ["power:Strength"],
    "RELIC.TORMENTOUS_COLLAR": ["power:Weak"],
    "RELIC.REPTILE_TRINKET": ["power:Strength"],
}

NEVER = {
    "CARD.BULK_UP": ["dark slots", "frost slots", "glass slots", "lightning slots", "plasma slots"],
    "RELIC.EMBER_TEA": ["power:Strength"],
    "RELIC.TEA_OF_DISCOURTESY": ["status"],
}


def pairs_of(synergy):
    """{item id: sorted made tags}: cards over every row that can make them, relics from their one row."""
    out = {}
    for card, row in synergy["cards"].items():
        out.setdefault(card, set()).update(row[0])
    for card, variants in synergy.get("cardVariants", {}).items():
        for row in variants:
            out.setdefault(card, set()).update(row[0])
    for card, rolls in synergy.get("cardRolls", {}).items():
        for variants in rolls.values():
            for row in variants:
                out.setdefault(card, set()).update(row[0])
    for relic, row in synergy["relics"].items():
        out.setdefault(relic, set()).update(row[0])
    return {k: sorted(v) for k, v in sorted(out.items())}


def row_of(item, tag):
    if tag in REQUIRES.get(item, {}):
        return {"class": "requires", "requires": REQUIRES[item][tag]}
    if tag in UNSUPPORTED.get(item, []):
        return "unsupported"
    if tag in NEVER.get(item, []):
        return "never"
    return "always"


def main(path):
    synergy = json.loads(Path(path).read_text(encoding="utf-8"))["synergy"]
    pairs = pairs_of(synergy)
    # Every override must name a pair that is in the data (a briefed pair that is not there is a mistake here, not a row).
    for table in (REQUIRES, NEVER, UNSUPPORTED):
        for item, tags in table.items():
            for tag in tags:
                if tag not in pairs.get(item, []):
                    sys.exit(f"override {item} / {tag} is not in the synergy data")
    lines = []
    for item, tags in pairs.items():
        cells = ", ".join(f"{json.dumps(t)}: {json.dumps(row_of(item, t), separators=(', ', ': '))}" for t in tags)
        lines.append(f"      {json.dumps(item)}: {{ {cells} }}")
    block = ('    "sourceConditionsNote": "DRAFT for the owner (2026-12-08): what each card or relic needs from the deck before a tag it makes counts '
             'toward another card (pairings, feeders, requirement keys). One row per (item, made tag) of the synergy file, generated by '
             'tools/gen_source_conditions.py; the overrides are read off the game code. Classes: always (no condition), requires (needs the '
             'listed requirementKeys, counted over usable non-starter deck cards other than the item itself, chains allowed, a ring with no '
             'independent source never starts), unsupported (waits on combat, enemy or party state that cannot be counted, kept), never (the '
             'tag is wrong for the item or lasts a fight or two: always dropped). A pair with no row (a newer synergy file) reads as always.",\n'
             '    "sourceConditions": {\n' + ",\n".join(lines) + "\n    },\n")
    text = ADVICE.read_text(encoding="utf-8")
    pattern = re.compile(r'    "sourceConditionsNote": .*?\n    "sourceConditions": \{\n.*?\n    \},\n', re.S)
    if pattern.search(text):
        text = pattern.sub(lambda m: block, text, count=1)
    else:
        anchor = '    "conditions": {\n'
        assert text.count(anchor) == 1
        text = text.replace(anchor, block + anchor)
    ADVICE.write_text(text, encoding="utf-8", newline="")
    json.loads(text)
    FIXTURE.write_text("{\n" + ",\n".join(f"{json.dumps(k)}:{json.dumps(v)}" for k, v in pairs.items()) + "\n}\n", encoding="utf-8")
    counts = {"always": 0, "requires": 0, "unsupported": 0, "never": 0}
    for item, tags in pairs.items():
        for tag in tags:
            r = row_of(item, tag)
            counts[r if isinstance(r, str) else r["class"]] += 1
    print(len(pairs), "items,", sum(len(t) for t in pairs.values()), "pairs", counts)


if __name__ == "__main__":
    main(sys.argv[1])
