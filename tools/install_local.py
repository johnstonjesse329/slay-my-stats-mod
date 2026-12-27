"""tools/install_local.py -- install this checkout's mod build into the local game, each step failing loudly.

    python tools/install_local.py [--game-dir DIR] [--backup-root DIR] [--remote origin] [--branch gamma]
    python tools/install_local.py --dry-run          # print the 8 steps with resolved paths and commands; change nothing
    python tools/install_local.py --verify-loaded    # after starting the game: did that build load and run the bot?

The steps, printed as [n/8]:
  1  refuse while SlayTheSpire2.exe runs; skip step 2 when HEAD is already the pushed version commit
  2  python tools/version.py push <branch>; then the remote tag of the manifest version must name this build
  3  dotnet build -c Release --no-incremental
  4  workshop/stage.ps1 -Uploads Off (PowerShell 7, AWS_PROFILE=sms-claude)
  5  python tools/check_mod_rules.py --package workshop/content, then python tools/check_per_frame.py
  6  snapshot what is installed now into <backup-root>/<installed version>[-<UTC stamp>]/ (default backup root:
     E:\\GitHub repos\\slay-my-stats\\local_data\\mod_backups); a path that is absent is recorded as absent
  7  copy the staged managed files into <game>\\mods\\SlayMyStats; botnet/ is replaced as a unit, so stale files go
  8  verify one sha256 digest of the managed files, installed against staged; on a failure in 7 or 8 the snapshot is
     restored (absent paths removed again) and re-verified

Managed paths: SlayMyStats.dll, SlayMyStats.json, THIRD_PARTY_NOTICES.md (staged by stage.ps1, shipped with the dll
for its licence notices; identical to the repo's copy) and botnet/. Nothing else in the mod folder is touched:
SlayMyStats.config.json is the player's own (the staged one is only the Workshop default), advice.json is the mod's
cache, *.bak* files are kept.

Releases (tools/release.py): before step 1 nothing is pushed or touched unless HEAD is the active release's
tip (or that tip plus only `Version v...` commits, what step 2 adds); otherwise it refuses, naming `release.py ready`
and `release.py merge`. The queue is read from <git common dir>/release-queue.json under release-queue.lock.
After step 8's digest matched, the release is marked deployed to gamma in that file (as `release.py mark-shipped
gamma` does); a failed or aborted install records nothing. SHIP_ALLOW_ADHOC=1 skips the check (loud warning, logged
to .install/adhoc.log; humans only). The whole install runs under an OS lock, <git common dir>/install-local.lock:
a second install_local in the same repo refuses at once and prints the holder's pid, start time and HEAD.

Steps 6-8 also hold a lock file in the temp folder (one per game folder); the game process is checked again right before
step 7. Any failure prints what failed and what state the game folder is in, and exits 1. A finished install writes
.install/last.json (version, installed_at UTC, game_dir); --verify-loaded passes it to
tools/check_game_log.py --version <v> --newer-than <installed_at> and passes only on that tool's exit 0
(1 = a bot failure was logged, 2 = no session started since the install: unverified).
"""
import argparse
import datetime
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

if os.name == "nt":
    import msvcrt
else:
    import fcntl

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(Path(__file__).resolve().parent))
import version as versiontool  # noqa: E402

DEFAULT_GAME = r"E:\SteamLibrary\steamapps\common\Slay the Spire 2"
DEFAULT_BACKUPS = r"E:\GitHub repos\slay-my-stats\local_data\mod_backups"
GAME_EXE = "SlayTheSpire2.exe"
FILES = ("SlayMyStats.dll", "SlayMyStats.json", "THIRD_PARTY_NOTICES.md")
DIRS = ("botnet",)
MANAGED = FILES + DIRS
STAGED = ROOT / "workshop" / "content"
STATE_DIR = ".install"  # the tool's own output folder in the checkout, never source
LAST = ROOT / STATE_DIR / "last.json"
TOTAL = 8


class Fail(Exception):
    """A step failed; args are (what failed, what state things are in)."""


# ---- helpers the tests replace -------------------------------------------------------------------------------

def run_cmd(cmd, env=None, cwd=None, capture=False):
    r = subprocess.run(cmd, cwd=cwd or ROOT, env=env, text=True, encoding="utf-8", errors="replace",
                       capture_output=capture)
    return r.returncode, (r.stdout or "") if capture else ""


def git(*args):
    """(returncode, stdout) of a git command in this checkout."""
    return run_cmd(["git", *args], capture=True)


def game_running() -> bool:
    code, out = run_cmd(["tasklist", "/FI", f"IMAGENAME eq {GAME_EXE}", "/FO", "CSV", "/NH"], capture=True)
    if code != 0:
        raise Fail(f"tasklist failed (exit {code}); can't tell whether the game runs", "nothing changed")
    return GAME_EXE.lower() in out.lower()


# ---- step 2: push decision -----------------------------------------------------------------------------------

def head_is_pushed(remote: str, branch: str) -> tuple:
    """(skip, reason): HEAD is the commit the remote tag of its manifest version names, and remote <branch> has it."""
    code, head = git("rev-parse", "HEAD")
    head = head.strip()
    if code or not head:
        raise Fail("git rev-parse HEAD failed", "nothing changed")
    code, text = git("show", f"HEAD:{versiontool.MANIFEST}")
    if code:
        raise Fail(f"can't read {versiontool.MANIFEST} at HEAD", "nothing changed")
    tag = json.loads(text.lstrip("\ufeff"))["version"]
    tagged = remote_tag_commit(remote, tag)
    if tagged != head:
        return False, f"remote tag {tag} is {tagged or 'missing'}, HEAD is {head[:10]}"
    code, out = git("ls-remote", remote, f"refs/heads/{branch}")
    tip = out.split()[0] if code == 0 and out.strip() else ""
    if not tip:
        return False, f"{remote}/{branch} not found"
    if tip != head:
        git("fetch", "--quiet", remote, branch)  # best effort: gives the ancestry check the objects
        if git("merge-base", "--is-ancestor", head, tip)[0] != 0:
            return False, f"{remote}/{branch} ({tip[:10]}) doesn't contain HEAD"
    return True, f"HEAD {head[:10]} is {tag} on the remote and {remote}/{branch} contains it"


def require_tag_at_head(remote: str, tag: str) -> None:
    """Loud guard: the tag of the version about to be built must name HEAD, remote and local alike."""
    code, head = git("rev-parse", "HEAD")
    head = head.strip()
    if code or not head:
        raise Fail("git rev-parse HEAD failed", "nothing installed")
    remote_at = remote_tag_commit(remote, tag)
    if remote_at != head:
        raise Fail(f"version {tag} is tagged on {remote} at {remote_at[:10] or 'nothing'}, not at the commit to build "
                   f"({head[:10]}); two builds must never share a version name", "nothing installed")
    lcode, local_at = git("rev-parse", f"refs/tags/{tag}^{{commit}}")
    if lcode == 0 and local_at.strip() != head:
        raise Fail(f"local tag {tag} is at {local_at.strip()[:10]}, not at the commit to build ({head[:10]}); "
                   "two builds must never share a version name", "nothing installed")


def remote_tag_commit(remote: str, tag: str) -> str:
    """The commit the remote's tag names (an annotated tag is peeled), or ''."""
    code, out = git("ls-remote", "--tags", remote, f"refs/tags/{tag}", f"refs/tags/{tag}^{{}}")
    if code:
        raise Fail(f"git ls-remote {remote} failed (exit {code})", "nothing changed in the game folder")
    found = {}
    for line in out.splitlines():
        sha, _, ref = line.partition("\t")
        found[ref.strip()] = sha
    return found.get(f"refs/tags/{tag}^{{}}") or found.get(f"refs/tags/{tag}") or ""


def is_tool_output(path: str) -> bool:
    """Files this tool writes into the checkout (STATE_DIR); they are never part of the mod."""
    return path == STATE_DIR or path.startswith(STATE_DIR + "/")


def uncommitted_shipped() -> list:
    """Changed or untracked paths (git status --porcelain) that count as part of the mod per version.shipped()."""
    code, out = git("status", "--porcelain", "--untracked-files=all")
    if code:
        raise Fail("git status failed", "nothing changed")
    paths = []
    for line in out.splitlines():
        path = line[3:].split(" -> ")[-1].strip().strip('"')
        if path and not is_tool_output(path) and versiontool.shipped(path):
            paths.append(path)
    return paths


def push_version(remote: str, branch: str) -> str:
    code, _ = run_cmd([sys.executable, str(ROOT / "tools" / "version.py"), "push", branch, "--remote", remote])
    if code:
        raise Fail(f"version.py push {branch} failed (exit {code})",
                   "nothing installed; the commit/tag may exist locally, rerun is safe")
    code, head = git("rev-parse", "HEAD")
    code2, text = git("show", f"HEAD:{versiontool.MANIFEST}")
    if code or code2:
        raise Fail("can't read HEAD after the push", "nothing installed")
    tag = json.loads(text.lstrip("\ufeff"))["version"]
    tagged = remote_tag_commit(remote, tag)
    head = head.strip()
    # A version names exactly one commit: the tag of the built version must be the built commit itself.
    if tagged != head:
        raise Fail(f"remote tag {tag} is {tagged or 'missing'} after the push, not this build ({head[:10]})",
                   "nothing installed")
    return tag


# ---- steps 6-8: transaction on the managed paths -------------------------------------------------------------

def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def md5_file(path: Path) -> str:
    return hashlib.md5(path.read_bytes()).hexdigest()


def entries(base: Path) -> dict:
    """{relative posix path: sha256 or 'dir'} of the managed paths under base; absent paths are left out."""
    found = {}
    for name in MANAGED:
        p = base / name
        if p.is_file():
            found[name] = sha256_file(p)
        elif p.is_dir():
            found[name] = "dir"
            for q in sorted(p.rglob("*")):
                found[q.relative_to(base).as_posix()] = "dir" if q.is_dir() else sha256_file(q)
    return found


def digest(found: dict) -> str:
    return hashlib.sha256("\n".join(f"{k}\t{v}" for k, v in sorted(found.items())).encode()).hexdigest()


def diff(want: dict, got: dict) -> list:
    out = [f"missing: {k}" for k in sorted(want.keys() - got.keys())]
    out += [f"extra: {k}" for k in sorted(got.keys() - want.keys())]
    out += [f"differs: {k}" for k in sorted(k for k in want.keys() & got.keys() if want[k] != got[k])]
    return out


def remove_path(p: Path) -> None:
    if p.is_dir() and not p.is_symlink():
        shutil.rmtree(p)
    elif p.exists() or p.is_symlink():
        p.unlink()


def installed_version(mods: Path) -> str:
    try:
        return json.loads((mods / "SlayMyStats.json").read_text("utf-8-sig"))["version"]
    except (OSError, ValueError, KeyError):
        return "none"


def snapshot(mods: Path, backup_root: Path, stamp: str) -> Path:
    """Copy the managed paths into a new backup folder (never overwriting or deleting one); returns the folder."""
    ver = installed_version(mods)
    safe = "".join(c if c.isalnum() or c in ".-_" else "_" for c in ver)
    now = entries(mods)
    dest = backup_root / safe
    if dest.exists():
        old = json.loads((dest / "snapshot.json").read_text("utf-8")) if (dest / "snapshot.json").exists() else {}
        if old.get("entries") == now:
            print(f"      backup {dest} already holds exactly this install; kept")
            return dest
        dest = backup_root / f"{safe}-{stamp}"
    work = backup_root / f".{dest.name}.partial"
    try:
        if work.exists():
            shutil.rmtree(work)  # our own leftover from an interrupted backup
        (work / "files").mkdir(parents=True)
        absent = []
        for name in MANAGED:
            src = mods / name
            if src.is_dir():
                shutil.copytree(src, work / "files" / name)
            elif src.is_file():
                shutil.copy2(src, work / "files" / name)
            else:
                absent.append(name)
        (work / "snapshot.json").write_text(json.dumps({"version": ver, "absent": absent, "entries": now,
                                                        "taken_at": stamp}, indent=2), "utf-8")
        if entries(work / "files") != now:
            raise Fail(f"backup copy in {work} doesn't match what is installed",
                       "nothing changed in the game folder")
        os.rename(work, dest)
    except BaseException as e:
        shutil.rmtree(work, ignore_errors=True)
        if isinstance(e, Fail) or not isinstance(e, Exception):
            raise
        raise Fail(f"backup failed: {type(e).__name__}: {e}", "nothing changed in the game folder") from e
    print(f"      backed up {ver} to {dest}" + (f" (absent: {', '.join(absent)})" if absent else ""))
    return dest


def restore(backup: Path, mods: Path) -> None:
    """Put every managed path back as the snapshot has it; each item is swapped in from a temp copy, and every item
    is tried even when one fails."""
    snap = json.loads((backup / "snapshot.json").read_text("utf-8"))
    problems = []
    for name in MANAGED:
        tmp, old = mods / f".{name}.restore", mods / f".{name}.restore-old"
        try:
            if name in snap["absent"]:
                remove_path(mods / name)
                continue
            src = backup / "files" / name
            mods.mkdir(parents=True, exist_ok=True)
            remove_path(tmp)
            remove_path(old)
            if src.is_dir():
                shutil.copytree(src, tmp)
                if (mods / name).exists():
                    os.rename(mods / name, old)
                os.rename(tmp, mods / name)
                remove_path(old)
            else:
                shutil.copy2(src, tmp)
                os.replace(tmp, mods / name)
        except OSError as e:
            problems.append(f"{name}: {type(e).__name__}: {e}")
            for p in (tmp,):
                try:
                    remove_path(p)
                except OSError:
                    pass
            if old.exists() and not (mods / name).exists():
                try:
                    os.rename(old, mods / name)
                except OSError:
                    pass
    left = diff(snap["entries"], entries(mods))
    if problems or left:
        raise Fail("restore incomplete: " + "; ".join(problems + left[:5]),
                   f"game folder inconsistent; snapshot in {backup}")


def copy_managed(staged: Path, mods: Path) -> None:
    mods.mkdir(parents=True, exist_ok=True)
    temps = [mods / f".{n}.new" for n in MANAGED] + [mods / f".{n}.old" for n in DIRS]
    try:
        for name in FILES:
            tmp = mods / f".{name}.new"
            shutil.copy2(staged / name, tmp)
            os.replace(tmp, mods / name)
        for name in DIRS:
            new, old = mods / f".{name}.new", mods / f".{name}.old"
            for p in (new, old):
                remove_path(p)
            shutil.copytree(staged / name, new)
            if (mods / name).exists():
                os.rename(mods / name, old)
            os.rename(new, mods / name)
            remove_path(old)
    finally:
        for p in temps:
            try:
                remove_path(p)
            except OSError:
                pass


def transact(staged: Path, mods: Path, backup_root: Path, recheck=None, log=print) -> str:
    """Steps 6-8. Returns the installed dll md5. Raises Fail; after a failure in 7-8 the snapshot is back."""
    missing = [n for n in MANAGED if not (staged / n).exists()]
    if missing:
        raise Fail(f"staged build lacks {', '.join(missing)} in {staged}", "nothing changed in the game folder")
    want = entries(staged)
    stamp = datetime.datetime.now(datetime.timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    log(f"[6/{TOTAL}] back up the installed managed files")
    backup = snapshot(mods, backup_root, stamp)
    if recheck:
        recheck()
    log(f"[7/{TOTAL}] copy the staged files into {mods}")
    problem = None
    try:
        copy_managed(staged, mods)
        log(f"[8/{TOTAL}] verify installed against staged")
        got = entries(mods)
        if digest(got) != digest(want):
            problem = "installed files differ from staged: " + "; ".join(diff(want, got)[:6])
        else:
            log(f"      sha256 digest {digest(got)[:16]}... matches ({len(got)} entries)")
    except BaseException as e:  # noqa: BLE001 - any failure, Ctrl+C included, must end in a restore
        problem = f"copy failed: {type(e).__name__}: {e}"
        interrupted = e if not isinstance(e, Exception) else None
    else:
        interrupted = None
    if problem:
        log(f"      {problem}; restoring the snapshot")
        restore(backup, mods)
        if interrupted:
            raise interrupted
        raise Fail(problem, f"game folder restored to the previous install (snapshot {backup}) and re-verified")
    return md5_file(mods / "SlayMyStats.dll")


# ---- lock ----------------------------------------------------------------------------------------------------

class Lock:
    def __init__(self, game_dir: Path):
        key = hashlib.sha1(str(game_dir).lower().encode()).hexdigest()[:12]
        self.path = Path(tempfile.gettempdir()) / f"slaymystats-install-{key}.lock"

    def __enter__(self):
        try:
            fd = os.open(self.path, os.O_CREAT | os.O_EXCL | os.O_WRONLY)
        except FileExistsError:
            raise Fail(f"another install holds {self.path}",
                       "nothing changed; delete the file if no install is running") from None
        os.write(fd, str(os.getpid()).encode())
        os.close(fd)
        return self

    def __exit__(self, *exc):
        try:
            self.path.unlink()
        except OSError:
            pass


# ---- release gate and install lock -----------------------------------------------------------------------
# install_local never imports tools/release.py (it is often copied alone into a worktree): it reads and writes
# <git common dir>/release-queue.json itself, under the same OS lock file (release-queue.lock) release.py uses.

QUEUE_FILE, QUEUE_LOCK = "release-queue.json", "release-queue.lock"
INSTALL_LOCK, INSTALL_HOLDER = "install-local.lock", "install-local.holder"
LOCK_WAIT_S = 60.0
LOCK_OFFSET = 1 << 20   # the byte the OS lock covers; the file never needs to be that long
ADHOC_LOG = ROOT / STATE_DIR / "adhoc.log"


def utc_now() -> str:
    return datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def common_dir() -> Path:
    code, out = git("rev-parse", "--git-common-dir")
    if code or not out.strip():
        raise Fail("git rev-parse --git-common-dir failed", "nothing pushed, tagged or installed")
    d = Path(out.strip())
    return d if d.is_absolute() else (ROOT / d).resolve()


class FileLock:
    """An OS lock on a file (released by the OS if the process dies). Blocks up to `wait` seconds (0 = try once)."""

    def __init__(self, path: Path, wait: float = LOCK_WAIT_S):
        self.path, self.wait, self.fd = Path(path), wait, None

    def _try(self) -> bool:
        try:
            if os.name == "nt":
                os.lseek(self.fd, LOCK_OFFSET, 0)
                msvcrt.locking(self.fd, msvcrt.LK_NBLCK, 1)
            else:
                fcntl.flock(self.fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
            return True
        except OSError:
            return False

    def __enter__(self):
        # The file stays empty: nothing is ever written to it (a write into a byte another process has locked
        # fails on Windows). The locked byte sits far past the end, which msvcrt.locking allows.
        self.path.parent.mkdir(parents=True, exist_ok=True)
        self.fd = os.open(str(self.path), os.O_RDWR | os.O_CREAT, 0o644)
        end = time.monotonic() + self.wait
        while not self._try():
            if time.monotonic() >= end:
                os.close(self.fd)
                raise TimeoutError(self.path.name)
            time.sleep(0.05)
        return self

    def __exit__(self, *exc):
        try:
            if os.name == "nt":
                os.lseek(self.fd, LOCK_OFFSET, 0)
                msvcrt.locking(self.fd, msvcrt.LK_UNLCK, 1)
            else:
                fcntl.flock(self.fd, fcntl.LOCK_UN)
        finally:
            os.close(self.fd)


class InstallLock:
    """One install_local at a time per repo (steps 2-8: the push, the tag, the build, the copy). A second run
    refuses at once and names the holder."""

    def __enter__(self):
        cd = common_dir()
        self.holder = cd / INSTALL_HOLDER
        self.lock = FileLock(cd / INSTALL_LOCK, wait=0)
        try:
            self.lock.__enter__()
        except TimeoutError:
            who = self.holder.read_text("utf-8").strip() if self.holder.exists() else "unknown"
            raise Fail(f"another install_local is running (holder: {who})",
                       "nothing pushed, tagged or installed; wait for it to finish") from None
        head = git("rev-parse", "HEAD")[1].strip()
        self.holder.write_text(f"pid {os.getpid()} since {utc_now()} HEAD {head[:10]} in {ROOT}", "utf-8")
        return self

    def __exit__(self, *exc):
        try:
            self.holder.unlink()
        except OSError:
            pass
        self.lock.__exit__(*exc)


def queue_release(data: dict):
    """The release entry of a queue file (chosen as release.py does); leaves it under "candidate"."""
    return versiontool.merge_release_keys(data)["candidate"]


def read_queue(cd: Path) -> dict:
    f = cd / QUEUE_FILE
    if not f.exists():
        return {}
    try:
        with FileLock(cd / QUEUE_LOCK):
            data = json.loads(f.read_text("utf-8"))
    except TimeoutError:
        raise Fail("the release queue is locked by another process (release-queue.lock)",
                   "nothing pushed, tagged or installed; try again in a moment") from None
    except ValueError as e:
        raise Fail(f"{f} is not valid JSON ({e})", "nothing pushed, tagged or installed") from None
    if data.get("version") != 1:
        raise Fail(f"{f} has version {data.get('version')!r}; this tool reads version 1", "nothing pushed, tagged or installed")
    return data


def head_is_release(tip: str, head: str) -> bool:
    """HEAD is the release's tip, or the tip plus only `Version v...` commits that change SlayMyStats.json
    (what version.py push adds; a rerun after a push starts from there)."""
    if head == tip:
        return True
    if git("merge-base", "--is-ancestor", tip, head)[0] != 0:
        return False
    if git("rev-list", "--merges", f"{tip}..{head}")[1].strip():
        return False
    subjects = git("log", "--format=%s", f"{tip}..{head}")[1].split("\n")
    changed = git("diff", "--name-only", "--no-renames", tip, head)[1].split()
    return all(x.startswith("Version v") for x in subjects if x.strip()) and changed == [versiontool.MANIFEST]


def release_gate(dry_run: bool = False):
    """The active release (dict) when HEAD is its tip; None when SHIP_ALLOW_ADHOC=1 skipped the check.
    Raises Fail, before anything is pushed or touched, otherwise."""
    if os.environ.get("SHIP_ALLOW_ADHOC") == "1" and not dry_run:
        msg = ("install_local: WARNING: SHIP_ALLOW_ADHOC=1, installing WITHOUT the release check "
               "(HEAD is not necessarily a release; for humans only).")
        print(msg)
        ADHOC_LOG.parent.mkdir(exist_ok=True)
        with open(ADHOC_LOG, "a", encoding="utf-8") as f:
            f.write(f"{utc_now()} {msg}\n")
        return None
    nothing = "nothing pushed, tagged or installed"
    c = queue_release(read_queue(common_dir()))
    how = ("Feature work goes through `python tools/release.py ready <branch> --summary ...`; the release session "
           "runs `python tools/release.py merge` and installs from that worktree.")
    if not c:
        raise Fail(f"no release exists. {how}", nothing)
    if c["state"] != "active":
        why = f" ({c['invalid_reason']})" if c.get("invalid_reason") else ""
        raise Fail(f"release {c['id']} is {c['state']}{why}. Build a new one: `python tools/release.py merge`.", nothing)
    code, head = git("rev-parse", "HEAD")
    head = head.strip()
    if code or not head:
        raise Fail("git rev-parse HEAD failed", nothing)
    if not head_is_release(c["tip"], head):
        raise Fail(f"HEAD {head[:10]} is not the active release's tip ({c['id']} is at {c['tip'][:10]}). {how}", nothing)
    return c


def recheck_release(release: dict) -> None:
    """Immediately before the copy into the game folder: the release must still be active at the same tip
    (a hold, drop or new merge during the build or the Workshop staging invalidates it). Raises Fail."""
    c = queue_release(read_queue(common_dir()))
    nothing = "nothing changed in the game folder (backup taken)"
    if not c or c["id"] != release["id"] or c["tip"] != release["tip"]:
        now = f"; the release is now {c['id']} at {c['tip'][:10]}" if c else "; no release exists"
        raise Fail(f"release {release['id']} was replaced during the install{now}", nothing)
    if c["state"] != "active":
        why = f" ({c['invalid_reason']})" if c.get("invalid_reason") else ""
        raise Fail(f"release {c['id']} became {c['state']}{why} during the install; it will not be copied into the game",
                   nothing)


def record_gamma(release: dict) -> str:
    """After a verified install: mark the release deployed to gamma, as release.py mark-shipped gamma does."""
    cd = common_dir()
    try:
        with FileLock(cd / QUEUE_LOCK):
            f = cd / QUEUE_FILE
            data = json.loads(f.read_text("utf-8")) if f.exists() else {}
            c = queue_release(data)
            if not c or c["id"] != release["id"] or c["tip"] != release["tip"] or c["state"] != "active":
                return "not recorded: the release changed while the install ran"
            c["gamma_deployed_at"] = utc_now()
            fd, tmp = tempfile.mkstemp(dir=cd, prefix=QUEUE_FILE + ".", suffix=".tmp")
            try:
                with os.fdopen(fd, "w", encoding="utf-8") as fh:
                    json.dump(data, fh, indent=2)
                    fh.write("\n")
                os.replace(tmp, f)
            except BaseException:
                try:
                    os.unlink(tmp)
                except OSError:
                    pass
                raise
    except (TimeoutError, OSError, ValueError) as e:
        return f"not recorded: {type(e).__name__}: {e}"
    return f"recorded: release {release['id']} deployed to gamma"


# ---- driver --------------------------------------------------------------------------------------------------

def stage_cmd() -> list:
    shell = shutil.which("pwsh")  # stage.ps1 uses PowerShell 7 syntax (??), which Windows PowerShell 5 can't parse
    if not shell:
        raise Fail("pwsh (PowerShell 7) not found; workshop/stage.ps1 needs it", "nothing installed")
    return [shell, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(ROOT / "workshop" / "stage.ps1"),
            "-Uploads", "Off"]


def plan(args, game_dir: Path, mods: Path, backup_root: Path) -> list:
    py = sys.executable
    return [
        f"refuse if {GAME_EXE} runs; skip step 2 if HEAD is already the pushed version commit",
        f"{py} tools/version.py push {args.branch} --remote {args.remote}  (then check the remote tag)",
        "dotnet build -c Release --no-incremental",
        f"pwsh -NoProfile -ExecutionPolicy Bypass -File workshop/stage.ps1 -Uploads Off  (AWS_PROFILE=sms-claude)",
        f"{py} tools/check_mod_rules.py --package workshop/content  (then {py} tools/check_per_frame.py)",
        f"snapshot {', '.join(MANAGED)} from {mods} into {backup_root}\\<installed version>  (lock: steps 6-8)",
        f"copy {STAGED} -> {mods}; botnet/ swapped as a unit; other files untouched",
        "verify one sha256 digest, installed == staged; on failure restore the snapshot",
    ]


def check_step(n: int, label: str, cmd, env=None) -> None:
    print(f"[{n}/{TOTAL}] {label}")
    code, _ = run_cmd(cmd, env=env)
    if code:
        raise Fail(f"{label} failed (exit {code})", "nothing installed; the game folder is untouched")


def install(args) -> int:
    game_dir = Path(args.game_dir)
    mods = game_dir / "mods" / "SlayMyStats"
    backup_root = Path(args.backup_root)
    if args.dry_run:
        try:
            c = release_gate(dry_run=True)
            print(f"release gate: ok, release {c['id']} tip {c['tip'][:10]}")
        except Fail as e:
            print(f"release gate: WOULD REFUSE: {e.args[0]}")
        for i, line in enumerate(plan(args, game_dir, mods, backup_root), 1):
            print(f"[{i}/{TOTAL}] {line}")
        print("dry run: nothing changed")
        return 0
    with InstallLock():
        release = release_gate()
        rc = run_install(args, game_dir, mods, backup_root, release)
        if rc == 0 and release:
            print(f"release: {record_gamma(release)}")
        return rc


def run_install(args, game_dir: Path, mods: Path, backup_root: Path, release=None) -> int:
    print(f"[1/{TOTAL}] game must be closed")
    if game_running():
        raise Fail(f"{GAME_EXE} is running", "nothing changed; close the game and run again")
    print(f"[2/{TOTAL}] push to {args.remote}/{args.branch}")
    dirty = uncommitted_shipped()
    if dirty:
        raise Fail("uncommitted changes to shipped files would be built under the pushed version's name: "
                   + ", ".join(dirty[:8]), "nothing changed; commit or remove them and run again")
    skip, why = head_is_pushed(args.remote, args.branch)
    if skip:
        print(f"      skipped: {why}")
        tag = json.loads(git("show", f"HEAD:{versiontool.MANIFEST}")[1].lstrip("\ufeff"))["version"]
    else:
        print(f"      pushing ({why})")
        tag = push_version(args.remote, args.branch)
    print(f"      version {tag}")
    require_tag_at_head(args.remote, tag)
    check_step(3, "dotnet build -c Release --no-incremental", ["dotnet", "build", "-c", "Release", "--no-incremental"])
    check_step(4, "stage the Workshop content (uploads off)", stage_cmd(), env={**os.environ, "AWS_PROFILE": "sms-claude"})
    check_step(5, "Workshop rules check on the staged package",
               [sys.executable, str(ROOT / "tools" / "check_mod_rules.py"), "--package", str(STAGED)])
    check_step(5, "per-frame and per-hover guard on the source",
               [sys.executable, str(ROOT / "tools" / "check_per_frame.py")])
    staged_version = json.loads((STAGED / "SlayMyStats.json").read_text("utf-8-sig"))["version"]
    if staged_version != tag:
        raise Fail(f"staged version {staged_version} is not the pushed {tag}", "nothing installed")

    def recheck():
        if game_running():
            raise Fail(f"{GAME_EXE} started during the install", "nothing changed in the game folder (backup taken)")
        if release:
            recheck_release(release)

    with Lock(game_dir):
        md5 = transact(STAGED, mods, backup_root, recheck)
    LAST.parent.mkdir(exist_ok=True)
    LAST.write_text(json.dumps({"version": tag, "installed_at": datetime.datetime.now(datetime.timezone.utc)
                                .strftime("%Y-%m-%dT%H:%M:%SZ"), "game_dir": str(game_dir)}, indent=2), "utf-8")
    print(f"installed {tag} (SlayMyStats.dll md5 {md5}); game load unverified: start the game, then run "
          f"python tools/install_local.py --verify-loaded")
    return 0


def verify_loaded() -> int:
    try:
        last = json.loads(LAST.read_text("utf-8"))
    except (OSError, ValueError):
        print(f"no install record at {LAST}; run the install first", file=sys.stderr)
        return 1
    code, _ = run_cmd([sys.executable, str(ROOT / "tools" / "check_game_log.py"),
                       "--version", last["version"], "--newer-than", last["installed_at"]])
    print(f"verify-loaded: {'passed' if code == 0 else 'NOT passed'} (check_game_log exit {code})")
    return code


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--game-dir", default=DEFAULT_GAME)
    ap.add_argument("--backup-root", default=DEFAULT_BACKUPS)
    ap.add_argument("--remote", default="origin")
    ap.add_argument("--branch", default="gamma")
    ap.add_argument("--dry-run", action="store_true")
    ap.add_argument("--verify-loaded", action="store_true")
    args = ap.parse_args(argv)
    if args.verify_loaded:
        return verify_loaded()
    try:
        return install(args)
    except Fail as e:
        what, state = e.args
        print(f"FAILED: {what}\nstate: {state}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
