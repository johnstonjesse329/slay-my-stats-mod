"""Tests for the Workshop rules guard (tools/check_mod_rules.py, tools/package_scan.py).

    python tools/test_check_mod_rules.py

Source: each tools/rules_fixtures/source/*.cs.txt holds one banned pattern and a first line "// expect: rule N" (or
"// expect: clean"); the test copies them, as .cs files in a subfolder, into a temp folder and scans it.
Package: a folder of made-up files (.exe, .so, .dylib, a non-.NET .dll, an unlisted .dll, a listed one) plus real
builds: the native + P/Invoke dlls of the botnet worktree's build (both must be flagged; skipped, loudly, if that
folder is absent) and a clean build of this mod (must pass; set SMST_CLEAN_BUILD to its folder, default is this
worktree's .godot/mono/temp/bin/Debug).
"""
import json
import os
import shutil
import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import check_mod_rules  # noqa: E402
import package_scan  # noqa: E402

ROOT = HERE.parent
FIXTURES = HERE / "rules_fixtures" / "source"
BOTNET = Path(r"E:\GitHub repos\smst-mod-wt-botnet-all\.godot\mono\temp\bin\Debug")
CLEAN = Path(os.environ.get("SMST_CLEAN_BUILD", ROOT / ".godot" / "mono" / "temp" / "bin" / "Debug"))

failures, skipped, passed = [], [], 0


def check(ok, what):
    global passed
    if ok:
        passed += 1
        print(f"  ok    {what}")
    else:
        failures.append(what)
        print(f"  FAIL  {what}")


def test_source():
    print("source scan")
    tmp = Path(tempfile.mkdtemp())
    try:
        for fx in sorted(FIXTURES.glob("*.cs.txt")):
            sub = tmp / fx.stem.replace(".cs", "") / "Deep"  # subfolder: the scan must recurse
            sub.mkdir(parents=True)
            (sub / (fx.name[:-4])).write_bytes(fx.read_bytes())
            expect = fx.read_text(encoding="utf-8-sig").splitlines()[0].replace("// expect:", "").strip()
            forbidden, _ = check_mod_rules.scan(sub.parent)
            rules = {r for _, _, r, _ in forbidden}
            if expect == "clean":
                check(not forbidden, f"{fx.name}: comments and strings are not hits")
            else:
                check(any(r.startswith(expect) for r in rules), f"{fx.name}: caught as {expect} ({sorted(rules)})")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


def test_package():
    print("package scan")
    tmp = Path(tempfile.mkdtemp())
    try:
        (tmp / "tool.exe").write_bytes(b"MZ")
        (tmp / "lib.so").write_bytes(b"\x7fELF")
        (tmp / "lib.dylib").write_bytes(b"x")
        (tmp / "garbage.dll").write_bytes(b"not a pe file at all")
        (tmp / "ext.gdextension").write_text("[configuration]")
        hits = dict((rel, why) for rel, why in package_scan.scan_folder(tmp, None))
        check("rule 1: native .exe file" in hits.get("tool.exe", ""), ".exe is flagged")
        check("native .so" in hits.get("lib.so", ""), ".so is flagged")
        check("native .dylib" in hits.get("lib.dylib", ""), ".dylib is flagged")
        check("rule 4" in hits.get("garbage.dll", ""), "an unreadable .dll is flagged (rule 4)")
        check("ext.gdextension" in hits, "a .gdextension file is flagged")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)

    if BOTNET.is_dir():
        hits = package_scan.scan_folder(BOTNET, ROOT / "SlayMyStats.json")
        by = {}
        for rel, why in hits:
            by.setdefault(rel, []).append(why)
        native = by.get("onnxruntime.dll", [])
        check(any("not a .NET assembly" in w for w in native), "onnxruntime.dll (native) flagged as not managed")
        managed = by.get("Microsoft.ML.OnnxRuntime.dll", [])
        check(any("P/Invoke imports" in w for w in managed), "Microsoft.ML.OnnxRuntime.dll flagged for P/Invoke imports")
        check(any("PInvokeImpl" in w for w in managed), "... and for PInvokeImpl methods")
        check(any("not the mod's own" in w or "neither the mod's own" in w for w in managed), "... and as an unlisted dll")
        check(package_scan.main([str(BOTNET)]) == 1, "the botnet build folder fails the scan (exit 1)")
        # listed in extra_dlls: the unlisted-dll hit goes away, the P/Invoke hit stays
        tmp = Path(tempfile.mkdtemp())
        try:
            shutil.copy(BOTNET / "Microsoft.ML.OnnxRuntime.dll", tmp)
            m = tmp / "m.json"
            m.write_text(json.dumps({"id": "SlayMyStats", "extra_dlls": ["Microsoft.ML.OnnxRuntime.dll"]}))
            why = [w for _, w in package_scan.scan_folder(tmp, m)]
            check(not any("neither" in w for w in why) and any("P/Invoke" in w for w in why),
                  "an extra_dlls entry lifts only the unlisted-dll hit")
        finally:
            shutil.rmtree(tmp, ignore_errors=True)
    else:
        skipped.append(f"botnet build folder missing: {BOTNET}")
        print(f"  SKIP  botnet build folder missing: {BOTNET}")

    if CLEAN.is_dir() and (CLEAN / "SlayMyStats.dll").exists():
        check(package_scan.main([str(CLEAN)]) == 0, f"a clean build output passes ({CLEAN})")
    else:
        skipped.append(f"clean build missing: {CLEAN}")
        print(f"  SKIP  clean build missing: {CLEAN} (dotnet build SlayMyStats.csproj first)")


def test_this_repo():
    print("this repo's source")
    forbidden, _ = check_mod_rules.scan()
    check(not forbidden, "no rule 1-4 hits in SlayMyStatsCode/")


if __name__ == "__main__":
    test_source()
    test_package()
    test_this_repo()
    print(f"\n{passed} passed, {len(failures)} failed, {len(skipped)} skipped")
    for s in skipped:
        print(f"  skipped: {s}")
    sys.exit(1 if failures else 0)
