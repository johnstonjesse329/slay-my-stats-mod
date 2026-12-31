"""Run the Probe's warm-up race test on the .NET runtime the game ships.

    python tools/warmup_race_game_runtime.py <game data_sts2_windows_x86_64> <new folder> [loops] [processes] [picks.json.gz]

Build first: dotnet build Probe -c Release. The game folder is only read: its dlls and the built Probe are copied into the new folder,
which then holds a self-contained app (hostfxr and coreclr beside it, so no installed runtime is used).
"""
import json
import shutil
import subprocess
import sys
from pathlib import Path

PROBE = Path(__file__).resolve().parent.parent / "Probe" / "bin" / "Release" / "net9.0"


def main() -> int:
    if len(sys.argv) < 3:
        print(__doc__)
        return 2
    game, out = Path(sys.argv[1]), Path(sys.argv[2])
    config = json.loads((game / "sts2.runtimeconfig.json").read_text(encoding="utf-8"))
    out.mkdir(parents=True)
    shutil.copytree(PROBE, out, dirs_exist_ok=True)
    # Over the Probe's own copies, and with the game's dependency list: a self-contained app on the game's runtime.
    for dll in game.glob("*.dll"):
        shutil.copy2(dll, out)
    shutil.copy2(game / "sts2.deps.json", out / "SlayMyStatsProbe.deps.json")
    (out / "SlayMyStatsProbe.runtimeconfig.json").write_text(json.dumps(config), encoding="utf-8")
    return subprocess.run([str(out / "SlayMyStatsProbe.exe"), "warmup-race", *sys.argv[3:]], cwd=out).returncode


if __name__ == "__main__":
    sys.exit(main())
