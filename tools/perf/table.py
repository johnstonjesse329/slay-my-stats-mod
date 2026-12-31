"""The audit table, from a check's results: one row per screen and entry point."""

# What a window measures that a reader would not guess from its name.
NOTES = {
    "shop_item": "the pick is made up (bot off): the mark's own work is what is measured",
    "map_lowhp": "health set to 5 so elites are tinted",
}


def cell(ops, cat):
    o = ops.get(cat)
    if not o:
        return "0"
    return f"{o['max_frame']}/f, {o['total']}" + (f" ({o['off']} off)" if o.get("off") else "")


def write(path, results, cost, budgets, failures):
    lines = ["# Performance audit: screens and entry points", ""]
    first = next(iter(results.values()))
    lines += [f"Game {first.get('game')}, mod {first.get('mod_version')}. Headless, offline, bot picks off, one core.",
              "Operations are `most in one frame/f, total in the window`. A row is the entry point at the bottom of the stack; "
              "everything done under it is charged to it.",
              "Count results cover the windows below. Time and bytes come from the optional timing pass.", "",
              f"Check result: {'FAILED' if failures else 'passed'}.", "",
              "| Screen | Entry point | Calls/frame | us median / p95 | Bytes/call | File ops (System.IO, store, Godot) "
              "| Node searches (+GetAllSlots) | Reflection | JSON | Table copies, row parses | Thread | Status |",
              "|---|---|---|---|---|---|---|---|---|---|---|---|"]
    for scenario, r in results.items():
        timed = {(w["name"], e["entry"]): e for w in cost.get(scenario, {}).get("windows", []) for e in w["entries"]}
        broken = {p.split(":")[0].removeprefix("window ").strip(): p for p in r["problems"] if p.startswith("window ")}
        for w in r["windows"]:
            for e in w["entries"]:
                ops, c = e["ops"], timed.get((w["name"], e["entry"]))
                thread = "main" if not e["off_calls"] else ("off" if not e["calls"] else "both")
                status = "check failed" if failures else "counts passed" + ("" if c else "; time not measured")
                if w["name"] in broken:
                    status = "not proven: " + broken[w["name"]]
                if w["name"] in NOTES:
                    status += f" ({NOTES[w['name']]})"
                n = e["calls"] + e["off_calls"]
                calls = f"{n} total" if w.get("transition") else f"{n / w['frames']:.3g}"
                lines.append(
                    f"| {w['name']} | {e['entry']} | {calls} | "
                    + (f"{c['us_median']} / {c['us_p95']} | {c['bytes_median']} | " if c else "- | - | ")
                    + f"{cell(ops, 'file')}, {cell(ops, 'store')}, {cell(ops, 'godotfile')} | "
                    + f"{cell(ops, 'search')} (+{cell(ops, 'slots')}) | {cell(ops, 'reflection')} | {cell(ops, 'json')} | {cell(ops, 'copy')}, {cell(ops, 'parse')} | "
                    + f"{thread} | {status} |")
    ran = set().union(*(set(r.get("called_ever", [])) for r in results.values()))
    inventory = {k: v for r in results.values() for k, v in r.get("inventory", {}).items()}
    rows = {e["entry"] for r in results.values() for w in r["windows"] for e in w["entries"]}
    lines += ["", f"## Entry points from the built dll: {len(inventory)}", "",
              f"{len(set(inventory) & rows)} have a row above, {len(set(inventory) & ran - rows)} ran only under another entry "
              f"point or between windows, {len(set(inventory) - ran)} never ran.", "",
              "### Ran, but no row of their own (not proven: no figures of their own)", ""]
    lines += [f"- {n} ({inventory[n]})" for n in sorted(set(inventory) & ran - rows)]
    lines += ["", "### Never ran (not proven)", "",
              "That each of these did not run is measured; the reason given comes from reading the code.", "",
              "| Entry point | How the game reaches it | Reason |", "|---|---|---|"]
    lines += [f"| {n} | {inventory[n]} | {budgets['not_reached'].get(n, 'NO REASON WRITTEN')} |" for n in sorted(set(inventory) - ran)]
    lines += ["", "### Methods that could not be instrumented", ""]
    lines += [f"- {k}: {v}" for k, v in sorted(budgets["unpatched"].items())]
    if failures:
        lines += ["", "## Check failures", "", *(f"- {failure}" for failure in failures)]
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("\n".join(lines) + "\n", encoding="utf-8")
