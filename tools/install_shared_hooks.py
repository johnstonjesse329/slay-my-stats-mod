"""
tools/install_shared_hooks.py - Run the push guard and the main-pull hook in every worktree, whatever its branch.

    python tools/install_shared_hooks.py [--offline]
    python tools/install_shared_hooks.py --uninstall

Hooks normally come from each worktree's own githooks/ (core.hooksPath = "githooks"), so a worktree on an
old branch runs old hooks and lacks the current push guard. This installer takes the current files from
origin/main and publishes them once for the whole repository:

    <git-common-dir>/shared-hooks/   wrappers for every hook name found in any worktree's githooks/
                                     (plus pre-push and post-checkout), the CURRENT pointer, meta.json
    <git-common-dir>/shared-hooks/payload-<sha12>-<id>/
                                     tools/check_pushed_history.py (+ the modules it imports) and the
                                     post-checkout pull logic, extracted from one resolved SHA

Steps: fetch origin main (refuse if that fails, unless --offline, which uses the cached
refs/remotes/origin/main and says so), resolve it to a SHA, extract into a unique staging dir, check every
step, rename the staging dir into place (a hook never sees a partial payload; wrappers are replaced file by
file with an atomic rename and CURRENT is switched last), check that <git-common-dir>/old-history-shas.txt
exists, and only then set core.hooksPath in the common config to the absolute shared-hooks path. Prints the
installed SHA, the hook names and the previous hooksPath. Run it again after main changes.

Wrappers:
    pre-push      spools stdin, runs the installed guard in the pushing worktree (missing guard, missing SHA
                  list or a failed rev walk refuses the push), then runs the worktree's own githooks/pre-push
                  with the same arguments and the spooled stdin. A worktree whose own pre-push also runs the
                  guard runs it twice; that is accepted (the installed copy is the current one).
    post-checkout pulls main when a branch checkout lands on exactly refs/heads/main with a clean tree and no
                  rebase/am/bisect in progress; failures warn and exit 0. Then the worktree's own
                  githooks/post-checkout runs unless it is the same logic (same content or the same marker).
    every other   the worktree's own githooks/<name> with the same arguments and stdin, its status passed
                  on; absent means exit 0.

Every wrapper exports SHARED_HOOKS=1 before it calls a branch hook. A branch hook run without it (git ran
githooks/ directly because core.hooksPath points there) prints "SHARED HOOKS NOT ACTIVE" with the fix; a
branch pre-push also refuses.

--uninstall restores the previous core.hooksPath (recorded in meta.json), or unsets it when there was none.
Worktrees whose own config overrides core.hooksPath are reported: the shared hooks do not run there.
"""
import argparse
import json
import os
import re
import subprocess
import sys
import uuid
from pathlib import Path

MARKER = "SMST_POST_CHECKOUT_PULL"
GUARD = "tools/check_pushed_history.py"
PULL_SRC = "githooks/post-checkout"
PULL_NAME = "post-checkout-pull"
SHA_LIST = "old-history-shas.txt"
ALWAYS = ("pre-push", "post-checkout")

HEADER = """#!/bin/sh
# Installed by tools/install_shared_hooks.py; do not edit (rerun the installer).
# Every path handed to a native program (python.exe) must be a Windows mixed path (E:/dir with spaces):
# Git Bash's /e/dir form is only converted for native programs when MSYS_NO_PATHCONV is unset.
here=$(cd "$(dirname "$0")" && { pwd -W 2>/dev/null || cygpath -m "$PWD" 2>/dev/null || pwd; }) || exit 1
root=$(git rev-parse --show-toplevel 2>/dev/null || true)
own=""
[ -n "$root" ] && [ -f "$root/githooks/@NAME@" ] && own="$root/githooks/@NAME@"
run_own() {
    if [ -x "$own" ]; then "$own" "$@"; else sh "$own" "$@"; fi
}
pick_py() {
    for c in python3 python py; do
        if command -v "$c" >/dev/null 2>&1 && "$c" -c "import sys" >/dev/null 2>&1; then echo "$c"; return 0; fi
    done
    return 1
}
cur_dir() {
    cur=$(cat "$here/CURRENT" 2>/dev/null) || cur=""
    [ -n "$cur" ] && [ -d "$here/$cur" ] || return 1
    printf '%s\\n' "$here/$cur"
}
# Tells the branch hooks they were started by the shared hooks (they warn, or refuse a push, without it).
export SHARED_HOOKS=1
"""

PRE_PUSH = HEADER + r"""
refuse() { echo "pre-push (shared hooks): $1 Push refused." >&2; exit 1; }
spool=$(mktemp "${TMPDIR:-/tmp}/smst-prepush.XXXXXX") || refuse "cannot create a temp file."
trap 'rm -f "$spool"' EXIT
trap 'rm -f "$spool"; exit 1' HUP INT TERM
cat > "$spool" || refuse "cannot read the pushed ref lines."
cur=$(cur_dir) || refuse "no installed payload (rerun tools/install_shared_hooks.py)."
[ -f "$cur/tools/check_pushed_history.py" ] || refuse "the installed push guard is missing."
common=$(git rev-parse --path-format=absolute --git-common-dir 2>/dev/null) || refuse "cannot find the git directory."
[ -f "$common/old-history-shas.txt" ] || refuse "$common/old-history-shas.txt is missing, so rewritten history cannot be detected."
py=$(pick_py) || refuse "no working python for the push guard."
"$py" "$cur/tools/check_pushed_history.py" "$@" < "$spool" || refuse "the push guard failed."
if [ -n "$own" ]; then
    run_own "$@" < "$spool" || exit $?
fi
exit 0
"""

POST_CHECKOUT = HEADER + r"""
# Pull main only on a branch checkout that lands on exactly refs/heads/main, with a clean tree and no
# rebase/am/bisect in progress. Every failure here is a warning: the checkout already happened.
pull_main() {
    [ "$3" = "1" ] || return 0
    [ "$(git symbolic-ref -q HEAD)" = "refs/heads/main" ] || return 0
    for m in rebase-merge rebase-apply BISECT_LOG; do
        [ -e "$(git rev-parse --git-path "$m")" ] && return 0
    done
    [ -z "$(git status --porcelain --untracked-files=no 2>/dev/null)" ] || return 0
    cur=$(cur_dir) && [ -f "$cur/post-checkout-pull" ] || { echo "MAIN NOT UPDATED: shared hooks payload missing (rerun tools/install_shared_hooks.py)." >&2; return 0; }
    sh "$cur/post-checkout-pull" "$@" || echo "MAIN NOT UPDATED: the pull hook failed (status $?)." >&2
    return 0
}
pull_main "$@"
if [ -n "$own" ]; then
    cur=$(cur_dir) || cur=""
    if grep -q "SMST_POST_CHECKOUT_PULL" "$own" 2>/dev/null; then exit 0; fi
    if [ -n "$cur" ] && cmp -s "$own" "$cur/post-checkout-pull"; then exit 0; fi
    run_own "$@"
    exit $?
fi
exit 0
"""

GENERIC = HEADER + r"""
[ -n "$own" ] || exit 0
if [ -x "$own" ]; then exec "$own" "$@"; else exec sh "$own" "$@"; fi
"""


def git(*args: str, cwd=None, check=True, raw=False):
    got = subprocess.run(["git", *args], capture_output=True, cwd=cwd)
    if check and got.returncode != 0:
        raise SystemExit(f"install_shared_hooks: git {' '.join(args)} failed: "
                         f"{got.stderr.decode('utf-8', 'replace').strip()}")
    return got.stdout if raw else got.stdout.decode("utf-8", "replace").strip()


def blob(sha: str, path: str) -> bytes:
    got = subprocess.run(["git", "show", f"{sha}:{path}"], capture_output=True)
    if got.returncode != 0 or not got.stdout:
        raise SystemExit(f"install_shared_hooks: {path} is not readable at {sha[:12]}: "
                         f"{got.stderr.decode('utf-8', 'replace').strip()}")
    return got.stdout


def sibling_modules(sha: str, path: str, seen: dict) -> None:
    """Collect tools/<name>.py files that `path` imports, transitively."""
    text = seen[path].decode("utf-8", "replace")
    for name in re.findall(r"^\s*(?:import|from)\s+(\w+)", text, re.M):
        rel = f"tools/{name}.py"
        if rel in seen:
            continue
        probe = subprocess.run(["git", "cat-file", "-e", f"{sha}:{rel}"], capture_output=True)
        if probe.returncode == 0:
            seen[rel] = blob(sha, rel)
            sibling_modules(sha, rel, seen)


def write_atomic(path: Path, data: bytes, mode: int | None = None) -> None:
    tmp = path.with_name(f".{path.name}.{uuid.uuid4().hex[:8]}.tmp")
    tmp.write_bytes(data)
    if mode is not None:
        os.chmod(tmp, mode)
    os.replace(tmp, path)


def worktrees() -> list[Path]:
    out = git("worktree", "list", "--porcelain")
    return [Path(ln[len("worktree "):]) for ln in out.splitlines() if ln.startswith("worktree ")]


def hook_names(wts: list[Path]) -> list[str]:
    names = set(ALWAYS)
    for wt in wts:
        d = wt / "githooks"
        if d.is_dir():
            names |= {f.name for f in d.iterdir() if f.is_file() and not f.name.startswith(".")
                      and not f.name.endswith((".sample", ".md", ".txt"))}
    return sorted(names)


def common_dir() -> Path:
    return Path(git("rev-parse", "--path-format=absolute", "--git-common-dir"))


def config_file(common: Path) -> str:
    return str(common / "config")


def get_hooks_path(common: Path):
    got = subprocess.run(["git", "config", "--file", config_file(common), "--get", "core.hooksPath"],
                         capture_output=True)
    return got.stdout.decode().strip() if got.returncode == 0 else None


def install(offline: bool) -> int:
    common = common_dir()
    shared = common / "shared-hooks"
    if offline:
        print("install_shared_hooks: --offline, using the cached refs/remotes/origin/main (not fetched).")
    else:
        got = subprocess.run(["git", "fetch", "-q", "origin", "main"], capture_output=True)
        if got.returncode != 0:
            print("install_shared_hooks: git fetch origin main failed, refusing (use --offline to use the "
                  f"cached ref): {got.stderr.decode('utf-8', 'replace').strip()}", file=sys.stderr)
            return 1
    sha = git("rev-parse", "--verify", "-q", "refs/remotes/origin/main^{commit}", check=False)
    if not re.fullmatch(r"[0-9a-f]{40}", sha or ""):
        print("install_shared_hooks: refs/remotes/origin/main does not resolve.", file=sys.stderr)
        return 1

    files: dict[str, bytes] = {GUARD: blob(sha, GUARD)}
    sibling_modules(sha, GUARD, files)
    pull = blob(sha, PULL_SRC)
    if MARKER.encode() not in pull:
        print(f"install_shared_hooks: {PULL_SRC} at {sha[:12]} lacks the marker {MARKER}; refusing.",
              file=sys.stderr)
        return 1

    if not (common / SHA_LIST).is_file():
        print(f"install_shared_hooks: {common / SHA_LIST} is missing; the guard could not detect rewritten "
              "history. Refusing to install.", file=sys.stderr)
        return 1

    shared.mkdir(exist_ok=True)
    stage = shared / f".stage-{uuid.uuid4().hex[:10]}"
    stage.mkdir()
    try:
        for rel, data in files.items():
            dest = stage / rel
            dest.parent.mkdir(parents=True, exist_ok=True)
            dest.write_bytes(data)
            if dest.stat().st_size != len(data):
                raise SystemExit(f"install_shared_hooks: short write for {rel}")
        (stage / PULL_NAME).write_bytes(pull)
        payload = f"payload-{sha[:12]}-{uuid.uuid4().hex[:6]}"
        os.rename(stage, shared / payload)
    except BaseException:
        import shutil
        shutil.rmtree(stage, ignore_errors=True)
        raise

    wts = worktrees()
    names = hook_names(wts)
    templates = {"pre-push": PRE_PUSH, "post-checkout": POST_CHECKOUT}
    for name in names:
        text = templates.get(name, GENERIC).replace("@NAME@", name)
        write_atomic(shared / name, text.encode("utf-8"), 0o755)
    write_atomic(shared / "CURRENT", (payload + "\n").encode())

    previous = get_hooks_path(common)
    meta_path = shared / "meta.json"
    if previous == shared.as_posix() and meta_path.is_file():
        previous = json.loads(meta_path.read_text()).get("previous")
    write_atomic(meta_path, json.dumps({"sha": sha, "previous": previous, "hooks": names}).encode())

    got = subprocess.run(["git", "config", "--file", config_file(common), "core.hooksPath",
                          shared.as_posix()], capture_output=True)
    if got.returncode != 0:
        print(f"install_shared_hooks: could not set core.hooksPath: {got.stderr.decode().strip()}",
              file=sys.stderr)
        return 1

    old = sorted((p for p in shared.glob("payload-*") if p.name != payload),
                 key=lambda p: p.stat().st_mtime, reverse=True)
    import shutil
    for p in old[1:]:
        shutil.rmtree(p, ignore_errors=True)

    print(f"installed SHA: {sha}")
    print(f"hook names:    {', '.join(names)}")
    print(f"previous core.hooksPath: {previous if previous is not None else '(none)'}")
    print(f"core.hooksPath now:      {shared.as_posix()}")
    for wt in wts:
        got = subprocess.run(["git", "-C", str(wt), "config", "--show-origin", "core.hooksPath"],
                             capture_output=True)
        line = got.stdout.decode("utf-8", "replace").strip()
        if got.returncode == 0 and line and line.split("\t")[-1] != shared.as_posix():
            print(f"WARNING: worktree {wt} overrides core.hooksPath ({line}); the shared hooks do not run there.")
    return 0


def uninstall() -> int:
    common = common_dir()
    meta_path = common / "shared-hooks" / "meta.json"
    if not meta_path.is_file():
        print("install_shared_hooks: nothing to uninstall (no meta.json).", file=sys.stderr)
        return 1
    previous = json.loads(meta_path.read_text()).get("previous")
    cfg = config_file(common)
    if previous is None:
        subprocess.run(["git", "config", "--file", cfg, "--unset", "core.hooksPath"], capture_output=True)
        print("core.hooksPath unset (there was none before).")
    else:
        git("config", "--file", cfg, "core.hooksPath", previous)
        print(f"core.hooksPath restored to {previous}")
    return 0


def main(argv: list[str]) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--offline", action="store_true", help="use the cached origin/main instead of fetching")
    ap.add_argument("--uninstall", action="store_true", help="restore the previous core.hooksPath")
    args = ap.parse_args(argv[1:])
    return uninstall() if args.uninstall else install(args.offline)


if __name__ == "__main__":
    sys.exit(main(sys.argv))
