"""Check the mod's source against Mega Crit's Workshop mod rules (https://megacrit.com/sts2-mod-rules/).

    python tools/check_mod_rules.py            # the check; exit 1 on a hard-rule hit or new direct file access
    python tools/check_mod_rules.py --list     # also print every remaining direct file call, file:line
    python tools/check_mod_rules.py --package <folder>   # scan a build output / workshop stage folder (tools/package_scan.py)

Hard rules 1-4 (always fail, reported apart from the file-access baseline): no native code (DllImport,
LibraryImport, NativeLibrary, function pointers, GDExtension), no launching or stopping programs (Process.Start,
OS.Execute, OS.ShellOpen, OS.CreateProcess; links open through ModHelper.OpenLink), no runtime code, DLL or PCK
loading (Assembly.Load*, AssemblyLoadContext, LoadResourcePack), no runtime code generation (System.Reflection.Emit,
DynamicMethod, DynamicMethodDefinition, TypeBuilder, AssemblyBuilder, ILGenerator, Roslyn / Microsoft.CodeAnalysis).
Every .cs under SlayMyStatsCode/ counts, subfolders too. The built files are checked by tools/package_scan.py.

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
    "rule 1, native code": (
        r"\bDllImport\b|\bLibraryImport\b|\bNativeLibrary\b|\bGDExtension\w*"
        r"|\bMarshal\s*\.\s*(GetDelegateForFunctionPointer|GetFunctionPointerForDelegate)\b|\bdelegate\s*\*"
    ),
    "rule 2, launching or stopping a program": (
        r"\bProcess\s*\.\s*Start\b|\bnew\s+Process\s*\(|\bProcessStartInfo\b"
        r"|\bProcess\s*\.\s*GetCurrentProcess\s*\(\s*\)\s*\.\s*Kill\b|\.\s*Kill\s*\(\s*(true|false)?\s*\)"
        r"|\bOS\s*\.\s*(Execute|ShellOpen|CreateProcess|CreateInstance|Kill)\b"
    ),
    "rule 3, loading code or packs at runtime": (
        r"\bAssembly\s*\.\s*(Load|LoadFrom|LoadFile|UnsafeLoadFrom)\w*\b|\bAssemblyLoadContext\b|\bLoadResourcePack\b"
        r"|\bActivator\s*\.\s*CreateInstanceFrom\b|\bAppDomain\b[^;]*\.\s*Load\w*"
    ),
    "rule 3, generating code at runtime": (
        r"\bSystem\s*\.\s*Reflection\s*\.\s*Emit\b|\bDynamicMethod\b|\bDynamicMethodDefinition\b|\bTypeBuilder\b"
        r"|\bAssemblyBuilder\b|\bModuleBuilder\b|\bILGenerator\b|\bRoslyn\b|\bMicrosoft\s*\.\s*CodeAnalysis\b|\bCSharpScript\b"
    ),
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


def scan(code=CODE):
    """Every .cs under the folder, subfolders included (a file is named by its path below the folder)."""
    forbidden, direct = [], {}
    for path in sorted(code.rglob("*.cs")):
        name = path.relative_to(code).as_posix()
        text = strip(path.read_text(encoding="utf-8-sig"))
        for lineno, line in enumerate(text.splitlines(), 1):
            for rule, pattern in FORBIDDEN.items():
                if re.search(pattern, line):
                    forbidden.append((name, lineno, rule, line.strip()))
            for m in DIRECT.finditer(line):
                direct.setdefault(name, []).append((lineno, m.group(0)))
    return forbidden, direct


def main(argv):
    if "--package" in argv:  # only the package scan of a folder: check_mod_rules.py --package <folder>
        import package_scan
        rest = [a for a in argv if a != "--package"]
        return package_scan.main(rest)
    forbidden, direct = scan()
    baseline = json.loads(BASELINE.read_text()) if BASELINE.exists() else {}

    # Rules 1-4: any hit is a hard failure, whatever the baseline says.
    print("== Rules 1-4 (native code, launching programs, loading or generating code): new violations ==")
    for name, lineno, rule, line in forbidden:
        print(f"NEW VIOLATION ({rule}) {name}:{lineno}: {line}")
    print(f"{len(forbidden)} violation(s)" if forbidden else "none")

    # Rule 5 (not enforced by Mega Crit yet): direct file access, held to the baseline.
    print("\n== Rule 5 (direct file access instead of ModStorage): baseline ==")
    over = False
    total = 0
    for name, hits in sorted(direct.items()):
        allowed = baseline.get(name, 0)
        if name == SHIM:
            continue
        total += len(hits)
        if len(hits) > allowed:
            over = True
            print(f"ABOVE BASELINE: {name} has {len(hits)}, the baseline allows {allowed}")
    for name, allowed in baseline.items():
        if name not in direct or (len(direct[name]) < allowed and name != SHIM):
            have = len(direct.get(name, []))
            print(f"note: {name} is down to {have} (baseline {allowed}); lower it in {BASELINE.name}")
    if not over:
        print("within the baseline")
    if "--list" in argv or over:
        print(f"Direct file calls outside ModFiles: {total} in {len([k for k in direct if k != SHIM])} file(s)")
        for name, hits in sorted(direct.items()):
            shown = "shim, not counted" if name == SHIM else f"baseline {baseline.get(name, 0)}"
            print(f"  {name} ({len(hits)}; {shown})")
            if "--list" in argv or name != SHIM:
                for lineno, what in hits:
                    print(f"    {name}:{lineno}  {what}")

    print("\nmod rules summary:")
    print(f"  rules 1-4 (source): {'FAILED, ' + str(len(forbidden)) + ' new violation(s)' if forbidden else 'ok'}")
    print(f"  rule 5 file-access baseline: {'ABOVE BASELINE (existing, separate from rules 1-4)' if over else 'ok'}")
    print("  packages: run `check_mod_rules.py --package <folder>` on a build output or workshop/content (stage.ps1 does)")
    return 1 if (forbidden or over) else 0

if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
