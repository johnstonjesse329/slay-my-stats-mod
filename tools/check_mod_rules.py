"""Check the mod's source against Mega Crit's Workshop mod rules (https://megacrit.com/sts2-mod-rules/).

    python tools/check_mod_rules.py            # the check; exit 1 on a hard-rule hit or new direct file access
    python tools/check_mod_rules.py --list     # also print every remaining direct file call, file:line

Hard rules (always fail): no native code (DllImport, LibraryImport, NativeLibrary), no launching programs
(Process.Start, OS.Execute, OS.ShellOpen, OS.CreateProcess; links open through ModHelper.OpenLink), no
runtime code, DLL or PCK loading (Assembly.Load*, AssemblyLoadContext, LoadResourcePack, DynamicMethod,
TypeBuilder, AssemblyBuilder, ILGenerator, Roslyn / Microsoft.CodeAnalysis).

Direct file access is discouraged: the mod's own files go through ModFiles (the game's ModStorage). Every
direct File / Directory / DirAccess / FileStream ... call left in SlayMyStatsCode/ is listed, and the check
fails when a file has more of them than tools/mod_rules_baseline.json allows, so a new one can't slip in. Lower
a count (or drop a file) in the baseline when a call goes away. ModFiles.cs itself is the one place that
wraps System.IO for paths outside the mod's storage (the probe's folders, the game's own history files); it is
listed but not counted against anything.

Comments and string literals are ignored. Standard library only.
"""
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
CODE = ROOT / "SlayMyStatsCode"
BASELINE = Path(__file__).with_name("mod_rules_baseline.json")
SHIM = "ModFiles.cs"

FORBIDDEN = {
    "native code": r"\bDllImport\b|\bLibraryImport\b|\bNativeLibrary\b",
    "launching a program": r"\bProcess\s*\.\s*Start\b|\bOS\s*\.\s*(Execute|ShellOpen|CreateProcess|CreateInstance)\b|\bProcessStartInfo\b",
    "loading code or packs at runtime": r"\bAssembly\s*\.\s*(Load|LoadFrom|LoadFile|UnsafeLoadFrom)\w*\b|\bAssemblyLoadContext\b|\bLoadResourcePack\b|\bActivator\s*\.\s*CreateInstanceFrom\b",
    "generating code at runtime": r"\bDynamicMethod\b|\bTypeBuilder\b|\bAssemblyBuilder\b|\bILGenerator\b|\bRoslyn\b|\bMicrosoft\s*\.\s*CodeAnalysis\b|\bCSharpScript\b",
}

DIRECT = re.compile(
    r"\b(File|Directory|FileInfo|DirectoryInfo|DirAccess|FileAccess|FileStream|StreamWriter|StreamReader)\s*\.\s*\w+"
    r"|\bnew\s+(FileStream|FileInfo|DirectoryInfo|StreamWriter|StreamReader)\b"
    r"|\bOS\s*\.\s*GetUserDataDir\b|\bProjectSettings\s*\.\s*GlobalizePath\b|\bResourceSaver\s*\.\s*Save\b"
)


def strip(text: str) -> str:
    """The source with comments and string/char literals blanked, keeping line numbers."""
    out = []
    i, n = 0, len(text)
    while i < n:
        c = text[i]
        two = text[i:i + 2]
        if two == "//":
            while i < n and text[i] != "\n":
                i += 1
        elif two == "/*":
            j = text.find("*/", i + 2)
            j = n if j < 0 else j + 2
            out.append("".join("\n" if ch == "\n" else " " for ch in text[i:j]))
            i = j
        elif text.startswith('"""', i):
            j = text.find('"""', i + 3)
            j = n if j < 0 else j + 3
            out.append("".join("\n" if ch == "\n" else " " for ch in text[i:j]))
            i = j
        elif c == '"':
            verbatim = i > 0 and text[i - 1] == "@" or (i > 1 and text[i - 2:i] in ('@$', '$@'))
            j = i + 1
            while j < n:
                if verbatim and text[j] == '"' and text[j + 1:j + 2] == '"':
                    j += 2
                    continue
                if not verbatim and text[j] == "\\":
                    j += 2
                    continue
                if text[j] == '"' or (not verbatim and text[j] == "\n"):
                    break
                j += 1
            out.append('""' + "".join("\n" if ch == "\n" else " " for ch in text[i + 1:j]))
            i = j + 1
        elif c == "'" and re.match(r"'(\.[^']*|[^\'])'", text[i:i + 8]):
            j = text.index("'", i + 2 if text[i + 1] != "\\" else i + 3) + 1
            out.append("' '")
            i = j
        else:
            out.append(c)
            i += 1
    return "".join(out)


def scan():
    forbidden, direct = [], {}
    for path in sorted(CODE.glob("*.cs")):
        text = strip(path.read_text(encoding="utf-8-sig"))
        for lineno, line in enumerate(text.splitlines(), 1):
            for rule, pattern in FORBIDDEN.items():
                if re.search(pattern, line):
                    forbidden.append((path.name, lineno, rule, line.strip()))
            for m in DIRECT.finditer(line):
                direct.setdefault(path.name, []).append((lineno, m.group(0)))
    return forbidden, direct


def main(argv):
    forbidden, direct = scan()
    baseline = json.loads(BASELINE.read_text()) if BASELINE.exists() else {}
    failed = False

    for name, lineno, rule, line in forbidden:
        print(f"FORBIDDEN ({rule}) {name}:{lineno}: {line}")
        failed = True

    total = 0
    for name, hits in sorted(direct.items()):
        allowed = baseline.get(name, 0)
        if name == SHIM:
            continue
        total += len(hits)
        if len(hits) > allowed:
            failed = True
            print(f"NEW direct file access: {name} has {len(hits)}, the baseline allows {allowed}")
    for name, allowed in baseline.items():
        if name not in direct or (len(direct[name]) < allowed and name != SHIM):
            have = len(direct.get(name, []))
            print(f"note: {name} is down to {have} (baseline {allowed}); lower it in {BASELINE.name}")

    if "--list" in argv or failed:
        print(f"\nDirect file calls outside ModFiles: {total} in {len([k for k in direct if k != SHIM])} file(s)")
        for name, hits in sorted(direct.items()):
            shown = "shim, not counted" if name == SHIM else f"baseline {baseline.get(name, 0)}"
            print(f"  {name} ({len(hits)}; {shown})")
            if "--list" in argv or name != SHIM:
                for lineno, what in hits:
                    print(f"    {name}:{lineno}  {what}")
    print("mod rules: FAILED" if failed else "mod rules: ok (no hard-rule hits; direct file access within the baseline)")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
