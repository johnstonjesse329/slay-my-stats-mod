"""The record that the limit check (tools/check_perf.py) passed on what a release would ship.

usage: python tools/perf_stamp.py require    exit 0 when this commit has passed, else 3 with the command to run
                                             (any other code: the check itself could not run)

A full pass of check_perf.py on a clean tree writes <git common dir>/perf-stamps/<key> (shared by every worktree,
never committed). The key hashes the committed files that ship (version.shipped; the manifest's version number is
left out, so numbering a release keeps the stamp) and the check itself (TOOLING: its code and budgets). Releasing
needs that stamp: `version.py push <branch> --release` and `workshop/stage.ps1` (a release version, or -Uploads On)
both refuse without it. There is no override. The game's version is not part of the key.
"""
import argparse
import datetime
import hashlib
import re
import subprocess
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import version  # noqa: E402

TOOLING = ("tools/check_perf.py", "tools/perf_budgets.json", "tools/perf_stamp.py", "tools/perf/")
# Untracked files here would be built or measured without being part of the hashed commit (.cs anywhere, too).
UNTRACKED = ("SlayMyStatsCode/", "data/", "art/", "tools/perf/")
# Files a build picks up with no tracked file naming them, ignored ones included (.gitignore lists
# Directory.Build.props): the project folder's MSBuild and SDK files, and any compiled source.
BUILD_INPUTS = tuple(f":(glob,icase){p}" for p in (
    "*.props", "*.targets", "*.rsp", "*.user", "global.json", "nuget.config", "**/.editorconfig", "**/*.cs"))
NOT_COMPILED = ("obj/", "bin/", ".godot/", "Probe/", "tools/")  # build output, and what the .csproj leaves out
COMMAND = "python tools/check_perf.py"
REFUSED = 3  # not 1: a crash of this script exits 1, and workshop/stage.ps1 tells the two apart


def git(repo, *args) -> bytes:
    return subprocess.run(["git", *args], cwd=repo, check=True, capture_output=True).stdout


def dirty(repo) -> list:
    """What makes the working tree differ from the commit, as far as the build or the check can tell."""
    out, entries = [], iter(git(repo, "status", "--porcelain", "-z", "--untracked-files=all").decode("utf-8").split("\0"))
    for entry in entries:
        if not entry:
            continue
        state, path = entry[:2], entry[3:]
        if state[0] in "RC":
            next(entries, None)  # the old name
        if state != "??" or path.endswith(".cs") or path.startswith(UNTRACKED):
            out.append(path)
    others = git(repo, "ls-files", "--others", "-z", "--", *BUILD_INPUTS).decode("utf-8").split("\0")
    out += [p for p in others if p and p not in out and not p.startswith(NOT_COMPILED)]
    return out


def key(repo) -> str:
    """The hash of what HEAD ships and of the check that measures it."""
    h = hashlib.sha256()
    for entry in git(repo, "ls-tree", "-r", "-z", "--full-tree", "HEAD").decode("utf-8").split("\0"):
        if not entry:
            continue
        meta, path = entry.split("\t", 1)
        if not (version.shipped(path) or path.startswith(TOOLING)):
            continue
        blob = meta.split()[2]
        if path == version.MANIFEST:
            text = git(repo, "cat-file", "blob", blob).decode("utf-8-sig").replace("\r\n", "\n")
            blob = hashlib.sha256(re.sub(r'("version"\s*:\s*")[^"]*(")', r"\1\2", text, count=1).encode()).hexdigest()
        h.update(f"{path}\0{blob}\0".encode())
    return h.hexdigest()


def clean_key(repo):
    """key(), or None when the working tree is not the committed one."""
    return None if dirty(repo) else key(repo)


def stamp(repo, k) -> Path:
    common = Path(git(repo, "rev-parse", "--git-common-dir").decode("utf-8").strip())
    return (common if common.is_absolute() else Path(repo) / common) / "perf-stamps" / k


def record(repo, k) -> Path:
    path = stamp(repo, k)
    path.parent.mkdir(parents=True, exist_ok=True)
    head = git(repo, "rev-parse", "HEAD").decode().strip()
    path.write_text(f"passed {datetime.datetime.now(datetime.timezone.utc):%Y-%m-%dT%H:%M:%SZ} at {head}\n")
    return path


def refusal(repo):
    """Why this tree can't be released, or None."""
    changed = dirty(repo)
    if changed:
        return (f"Release refused: the tree has uncommitted changes ({', '.join(changed[:5])}). Commit them, then run "
                f"`{COMMAND}`.")
    if not stamp(repo, key(repo)).is_file():
        return (f"Release refused: the limit check has not passed for this mod code. Run `{COMMAND}` (the whole check, "
                "no --plant, --reuse, --mod-ref or --mod-source; needs the game copy, about 8 minutes), then release again.")
    return None


def main(argv=None) -> int:
    a = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    a.add_argument("command", choices=("require",))
    a.parse_args(argv)
    problem = refusal(git(".", "rev-parse", "--show-toplevel").decode("utf-8").strip())
    if problem:
        print(problem)
        return REFUSED
    print("perf stamp: this mod code has passed the limit check.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
