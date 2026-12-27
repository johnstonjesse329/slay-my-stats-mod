"""Guard against file reads in the mod's per-frame and per-hover code.

    python tools/check_per_frame.py          # the check; exit 1 on anything the baseline doesn't allow
    python tools/check_per_frame.py --list   # also print every counted line, file:line

Fails on, in any .cs under SlayMyStatsCode/:
  1. a per-frame or per-hover entry point beyond what tools/per_frame_baseline.json allows: `ProcessFrame +=`,
     `_Process(`, `_PhysicsProcess(`, `MouseEntered +=`, `.Draw +=`, `GuiInput +=`, `Timeout +=`, and Harmony patches
     on hover-tip types;
  2. in a file holding such an entry point, more `ModFiles.`, `ModConfig.`, `File.`, `RunCheckpoint.` or `_settings`
     uses than the baseline allows;
  3. a call to DisplaySettings.Read, UploadSettings.Read or ConfigEditor.Read outside the files that may read the
     config (ALLOWED_READERS below).
Every baseline entry carries a one-line note of what the handler reads.

Limits: this is a text scan. It does not follow calls, so a handler that calls a method in another file which reads is
not seen; only an in-game count of storage calls shows that. Comments and strings (code inside an interpolated string
included) are ignored. It runs from tools/install_local.py's check list only, not from tools/release.py's entry check.

Standard library only.
"""
import argparse
import json
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from check_mod_rules import strip  # noqa: E402

ROOT = Path(__file__).resolve().parent.parent
CODE = ROOT / "SlayMyStatsCode"
BASELINE = Path(__file__).with_name("per_frame_baseline.json")

ENTRY_POINTS = {
    "ProcessFrame +=": r"\bProcessFrame\s*\+=",
    "_Process(": r"\b_Process\s*\(",
    "_PhysicsProcess(": r"\b_PhysicsProcess\s*\(",
    "MouseEntered +=": r"\bMouseEntered\s*\+=",
    ".Draw +=": r"\.\s*Draw\s*\+=",
    "GuiInput +=": r"\bGuiInput\s*\+=",
    "Timeout +=": r"\bTimeout\s*\+=",
    "hover-tip patch": r"\bHarmonyPatch\s*\(\s*typeof\s*\(\s*[\w.]*HoverTip\w*\s*\)",
}
READS = {
    "ModFiles.": r"\bModFiles\s*\.",
    "ModConfig.": r"\bModConfig\s*\.",
    "File.": r"\bFile\s*\.",
    "RunCheckpoint.": r"\bRunCheckpoint\s*\.",
    "_settings": r"\b_settings\b",
}
CONFIG_READ = r"\b(DisplaySettings|UploadSettings|ConfigEditor)\s*\.\s*Read\s*\("
ALLOWED_READERS = {
    "MainFile.cs", "LiveRun.cs", "SettingsCache.cs", "DisplaySettings.cs", "UploadSettings.cs", "ConfigEditor.cs",
    "ModTickbox.cs",
}


def find(patterns: dict, text: str) -> dict:
    """{kind: [line numbers]} of the patterns found; a match may span lines."""
    found = {}
    for kind, pattern in patterns.items():
        for m in re.finditer(pattern, text):
            found.setdefault(kind, []).append(text.count("\n", 0, m.start()) + 1)
    return found


def scan(code=CODE):
    """(entry points, reads in files with an entry point, config reads outside the allowed files)."""
    entries, reads, outside = {}, {}, []
    for path in sorted(code.rglob("*.cs")):
        name = path.relative_to(code).as_posix()
        text = strip(path.read_text(encoding="utf-8-sig"))
        if found := find(ENTRY_POINTS, text):
            entries[name] = found
            if read := find(READS, text):
                reads[name] = read
        if name not in ALLOWED_READERS:
            for m in re.finditer(CONFIG_READ, text):
                outside.append((name, text.count("\n", 0, m.start()) + 1, m.group(1) + ".Read("))
    return entries, reads, outside


def check(code=CODE, baseline_path=BASELINE):
    """(failures, notes) as printable lines."""
    baseline = json.loads(baseline_path.read_text("utf-8"))
    entries, reads, outside = scan(code)
    failures = [f"CONFIG READ OUTSIDE THE ALLOWED FILES: {name}:{line}  {what}  (ask LiveRun.Settings instead)"
                for name, line, what in outside]
    notes = []
    for section, found, label in (("entry_points", entries, "ENTRY POINT"), ("reads", reads, "READ")):
        allowed = baseline.get(section, {})
        for name, kinds in found.items():
            for kind, lines in kinds.items():
                have, may = len(lines), allowed.get(name, {}).get(kind, {}).get("count", 0)
                if have > may:
                    failures.append(f"NEW {label}: {name} has {have} of `{kind}` (lines {', '.join(map(str, lines))}), "
                                    f"the baseline allows {may}")
        for name, kinds in allowed.items():
            for kind, entry in kinds.items():
                note = entry.get("note", "")
                if not note.strip() or "\n" in note:
                    failures.append(f"NO NOTE: {section} {name} `{kind}` needs a one-line note of what it reads")
                have = len(found.get(name, {}).get(kind, []))
                if have < entry.get("count", 0):
                    notes.append(f"note: {name} `{kind}` is down to {have} (baseline {entry['count']}); "
                                 f"lower it in {baseline_path.name}")
    return failures, notes


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--list", action="store_true", help="print every counted line")
    args = ap.parse_args(argv)
    failures, notes = check()
    if args.list:
        entries, reads, _ = scan()
        for found in (entries, reads):
            for name, kinds in found.items():
                for kind, lines in kinds.items():
                    print(f"  {name}:{','.join(map(str, lines))}  {kind}")
    for line in failures + notes:
        print(line)
    print("per-frame guard: " + (f"FAILED, {len(failures)} problem(s)" if failures else "ok"))
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
