"""
tools/whats_at.py — Say what the public mod has, from the remote at the moment of asking.

    python tools/whats_at.py <branch> [--has PATH ...] [--grep PATTERN]
    python tools/whats_at.py live

Local branches are not updated by `git fetch`, and neither is a stale origin/* ref, so neither
answers "is X in the public mod?". This tool fetches the exact branch from origin, pins the commit
it got (FETCH_HEAD, not a ref a concurrent fetch could move) and answers every check from that one
commit. --has reports whether each path exists there; --grep runs `git grep -n` there.

`live` says what Workshop subscribers have: the Workshop item's last-updated time (Steam's public
Web API, no key) matched to the newest release tag (vX.Y.Z, not -test.N) dated at or before it.
Tags are fetched fresh into refs/whats-at/tags/*; the match is by date, not by file contents.

If the fetch or the API fails there is no fallback to cached or local refs: it prints
"UNVERIFIED: <reason>".

Exit codes: 0 verified, 3 UNVERIFIED, 2 usage error.
"""
import argparse
import datetime
import json
import re
import subprocess
import sys
import urllib.parse
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
RELEASE = re.compile(r"^v\d+\.\d+\.\d+$")
STEAM_URL = "https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/"
TAG_NS = "refs/whats-at/tags/"
GREP_CAP = 50


class Unverified(Exception):
    pass


def reason(text: str) -> str:
    """The first `fatal:` line of git's output, else its first non-empty line, trimmed."""
    lines = [l.strip() for l in text.splitlines() if l.strip()]
    pick = next((l for l in lines if l.startswith("fatal:")), lines[0] if lines else "no output")
    return pick[:200]


def git(*args: str) -> str:
    r = subprocess.run(["git", *args], capture_output=True, text=True, encoding="utf-8")
    if r.returncode != 0:
        raise Unverified(f"git {args[0]} failed: {reason(r.stderr or r.stdout)}")
    return r.stdout.strip()


def utc(ts: int) -> str:
    return datetime.datetime.fromtimestamp(ts, datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def item_id() -> str:
    return (ROOT / "workshop" / "mod_id.txt").read_text(encoding="utf-8").strip()


def fetch_steam(item: str) -> int:
    """The Workshop item's time_updated (epoch seconds), from Steam's public API."""
    body = urllib.parse.urlencode({"itemcount": 1, "publishedfileids[0]": item}).encode()
    try:
        with urllib.request.urlopen(urllib.request.Request(STEAM_URL, data=body), timeout=30) as r:
            details = json.load(r)["response"]["publishedfiledetails"][0]
        return int(details["time_updated"])
    except Exception as e:
        raise Unverified(f"Steam API: {type(e).__name__}: {e}")


def branch_report(branch: str, has: list, pattern: str | None) -> int:
    git("fetch", "--quiet", "--no-tags", "origin", f"refs/heads/{branch}")
    sha = git("rev-parse", "FETCH_HEAD")
    print(f"origin/{branch} at {sha} (fetched {utc(int(datetime.datetime.now().timestamp()))})")
    for path in has:
        r = subprocess.run(["git", "cat-file", "-e", f"{sha}:{path}"], capture_output=True)
        print(f"{'present' if r.returncode == 0 else 'absent'}: {path}")
    if pattern is not None:
        r = subprocess.run(["git", "grep", "-n", pattern, sha], capture_output=True, text=True, encoding="utf-8")
        if r.returncode > 1:
            raise Unverified(f"git grep failed: {r.stderr.strip()}")
        lines = r.stdout.splitlines()
        for line in lines[:GREP_CAP]:
            print(line)
        if len(lines) > GREP_CAP:
            print(f"... {len(lines) - GREP_CAP} more matches not shown")
        if not lines:
            print(f"no match for {pattern!r}")
    return 0


def live_report(steam) -> int:
    updated = steam(item_id())
    git("fetch", "--quiet", "--no-tags", "--force", "origin", f"refs/tags/*:{TAG_NS}*")
    out = git("for-each-ref", "--format=%(refname:strip=3)\t%(*objectname)\t%(objectname)\t%(taggerdate:unix)\t%(committerdate:unix)", TAG_NS)
    tags = []
    for line in out.splitlines():
        name, peeled, obj, tagger, committer = line.split("\t")
        if RELEASE.match(name):
            when = int(tagger) if tagger else int(committer)
            tags.append((when, name, peeled or obj))
    tags.sort()
    chosen = [t for t in tags if t[0] <= updated]
    if not chosen:
        raise Unverified(f"no release tag dated at or before the Workshop update ({utc(updated)})")
    _, name, sha = chosen[-1]
    print(f"Workshop updated {utc(updated)}; newest release tag at or before then: {name} ({sha}) "
          "— matched by date, not by file contents")
    return 0


def main(argv=None, steam=fetch_steam) -> int:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")
    ap = argparse.ArgumentParser(prog="whats_at.py", description=__doc__,
                                 formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("target", help="a branch name on origin, or 'live'")
    ap.add_argument("--has", action="append", default=[], metavar="PATH", help="report whether PATH exists (repeatable)")
    ap.add_argument("--grep", metavar="PATTERN", help="git grep -n PATTERN in that commit")
    try:
        a = ap.parse_args(argv)
    except SystemExit as e:
        return 2 if e.code else 0
    if a.target == "live" and (a.has or a.grep):
        print("--has and --grep take a branch, not 'live'", file=sys.stderr)
        return 2
    try:
        return live_report(steam) if a.target == "live" else branch_report(a.target, a.has, a.grep)
    except Unverified as e:
        print(f"UNVERIFIED: {e}")
        return 3


if __name__ == "__main__":
    sys.exit(main())
