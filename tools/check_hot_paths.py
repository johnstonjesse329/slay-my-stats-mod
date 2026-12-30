"""Static gate: per-frame and per-hover code must not reach file, reflection, node-search or JSON-parse work.

    python tools/check_hot_paths.py                 # build the mod (Release, not installed) and check it
    python tools/check_hot_paths.py --dll X.dll     # check an already built dll, no mod build

Exit 0 clean, 1 findings, 2 could not build or check. It walks the built dll's IL (tools/hotpath/), following calls
across types; creating a delegate counts as calling it. Roots come from the IL: ProcessFrame handlers, the `live`
argument of AdviceButton.Offer, hover-tip Harmony patches, _Process/_PhysicsProcess/_Draw overrides, and Draw,
MouseEntered and FocusEntered handlers (not a window's focus, which is the app gaining focus).

tools/hotpath/allow.json lists what is let through, each with a written reason: {"from": method, "to": method or
"kind: Type.Member", "reason": ...}. An entry that no longer matches fails.

It cannot see: what game or library code does when called (only the call itself); calls through delegates it can't
trace (from collections, events or the game) and the game calling our overrides of its methods, both only counted
per root where the call is visible; Harmony patches on the game's own per-frame methods; signal connections, timers,
tweens and deferred calls other than the roots above; how often a branch runs; allocations and time.
tools/check_per_frame.py stays as the text scan.

Standard library only.
"""
import argparse
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
PROJECT = Path(__file__).with_name("hotpath") / "HotPath.csproj"
ALLOW = PROJECT.with_name("allow.json")
MOD_DLL = ROOT / ".godot" / "mono" / "temp" / "bin" / "Release" / "SlayMyStats.dll"
# A kind of root the mod is known to have: finding none means discovery broke, not that the path is clean.
REQUIRED = "processframe,live,hovertip"
# No build servers left running, so the caller's processor affinity holds for everything the build starts.
QUIET = ["-nologo", "-v:quiet", "-nodeReuse:false", "-p:UseSharedCompilation=false"]


def build(project, *extra) -> None:
    done = subprocess.run(["dotnet", "build", str(project), "-c", "Release", *QUIET, *extra],
                          capture_output=True, text=True, errors="replace")
    if done.returncode:
        print(done.stdout + done.stderr)
        raise SystemExit(2)


def tool() -> Path:
    build(PROJECT)
    return PROJECT.parent / "bin" / "Release" / "net9.0" / "HotPath.dll"


def check(dll, allow=None, require="", gate=None):
    """(exit code, report) of the walk over one dll."""
    args = ["dotnet", str(gate or tool()), str(dll)]
    if allow:
        args += ["--allow", str(allow)]
    if require:
        args += ["--require", require]
    done = subprocess.run(args, capture_output=True, text=True, errors="replace")
    return done.returncode, done.stdout + done.stderr


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--dll", type=Path, help="check this built dll instead of building the mod")
    args = ap.parse_args(argv)
    if not args.dll:
        build(ROOT / "SlayMyStats.csproj", "-p:InstallMod=false")
    code, report = check(args.dll or MOD_DLL, ALLOW, REQUIRED)
    print(report, end="")
    return code


if __name__ == "__main__":
    sys.exit(main())
