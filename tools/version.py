"""
tools/version.py — Give every pushed mod change its own version.

    python tools/version.py push <branch>             # test build: v0.0.7-test.N
    python tools/version.py push <branch> --release   # release: v0.0.7

`push` writes the next free version into SlayMyStats.json, commits it, tags the commit
with the version and pushes branch and tag together. N is one counter for all branches:
the remote's and local tags say which numbers are taken. A version names exactly one commit:
only the commit its tag points at is pushed as it is; any other commit takes the next free number.

`--release` refuses unless tools/check_perf.py has passed on this mod code (tools/perf_stamp.py).

githooks/pre-push runs `hook`, which refuses a branch push whose mod differs from the commit
tagged with its version. Changes to docs, tools, hooks and the probe don't need a version.
"""
import argparse
import json
import re
import subprocess
import sys

MANIFEST = "SlayMyStats.json"
UNSHIPPED = ("tools/", "githooks/", "Probe/", "workshop/", ".git", "LICENSE")
ZERO = "0" * 40
RELEASE = re.compile(r"^v(\d+)\.(\d+)\.(\d+)$")
TEST = re.compile(r"^v(\d+\.\d+\.\d+)-test\.(\d+)$")


def git(*args: str) -> str:
    return subprocess.run(["git", *args], check=True, capture_output=True, text=True,
                          encoding="utf-8").stdout.strip()


def shipped(path: str) -> bool:
    return not (path.endswith(".md") or path.startswith(UNSHIPPED))


def remote_tags(remote: str) -> dict:
    """{tag: commit}; an annotated tag reads as the commit it points to."""
    tags = {}
    for line in git("ls-remote", "--tags", remote).splitlines():
        sha, ref = line.split("\t")
        name = ref.removeprefix("refs/tags/")
        if name.endswith("^{}"):
            tags[name[:-3]] = sha
        else:
            tags.setdefault(name, sha)
    return tags


def next_version(tags, release: bool) -> str:
    """The patch after the newest release, or that patch's next test number."""
    released = [tuple(map(int, m.groups())) for t in tags if (m := RELEASE.match(t))]
    major, minor, patch = max(released, default=(0, 0, 0))
    base = f"{major}.{minor}.{patch + 1}"
    if release:
        return f"v{base}"
    used = [int(m[2]) for t in tags if (m := TEST.match(t)) and m[1] == base]
    return f"v{base}-test.{max(used, default=0) + 1}"


def version_at(commit: str) -> str:
    return json.loads(git("show", f"{commit}:{MANIFEST}"))["version"]


def changed(old: str, new: str) -> list:
    return git("diff", "--name-only", "--no-renames", old, new).splitlines()


def unchanged_since(tagged: str, commit: str) -> bool:
    """Whether commit holds the same mod as the commit that carries its version."""
    try:
        return not any(map(shipped, changed(tagged, commit)))
    except subprocess.CalledProcessError:
        return False  # the tagged commit isn't here, so it can't be compared


def check(remote: str, lines: list) -> list:
    """Problems with a push, from the lines git gives a pre-push hook."""
    refs = [line.split() for line in lines if line.strip()]
    pushed_tags = {r[2].removeprefix("refs/tags/"): r[1] for r in refs if r[2].startswith("refs/tags/")}
    problems, taken = [], None
    for _, local, ref, _ in refs:
        if not ref.startswith("refs/heads/") or local == ZERO:
            continue
        version = version_at(local)
        if taken is None:
            taken = remote_tags(remote)
        tagged = taken.get(version)
        if tagged is None and version in pushed_tags:
            tagged = git("rev-parse", f"{pushed_tags[version]}^{{commit}}")
        if not tagged:
            problems.append(f"{ref.removeprefix('refs/heads/')}: version {version} isn't tagged.")
        elif not unchanged_since(tagged, local):
            problems.append(f"{ref.removeprefix('refs/heads/')}: version {version} is already used by another build.")
    return problems


def candidate_tip() -> str:
    """The active release candidate's tip from <git common dir>/release-queue.json; "" when there is none
    or the queue can't be read (then no rewrite is allowed)."""
    try:
        cd = git("rev-parse", "--path-format=absolute", "--git-common-dir")
        with open(f"{cd}/release-queue.json", encoding="utf-8") as f:
            data = json.load(f)
        c = data.get("candidate") if data.get("version") == 1 else None
        return c["tip"] if c and c.get("state") == "active" else ""
    except (OSError, ValueError, KeyError, TypeError, AttributeError, subprocess.CalledProcessError):
        return ""


def head_is_candidate(tip: str, head: str) -> bool:
    """HEAD is the candidate's tip, or the tip plus only `Version v...` commits that change only the manifest."""
    if not tip:
        return False
    if head == tip:
        return True
    try:
        git("merge-base", "--is-ancestor", tip, head)
        if git("rev-list", "--merges", f"{tip}..{head}"):
            return False
        subjects = git("log", "--format=%s", f"{tip}..{head}").splitlines()
        return all(x.startswith("Version v") for x in subjects) and changed(tip, head) == [MANIFEST]
    except subprocess.CalledProcessError:
        return False


def candidate_lease(remote: str, branch: str, head: str) -> list:
    """For `gamma` pushed from the active candidate: the --force-with-lease arguments pinned to the freshly
    fetched remote tip, after listing the commits the rewrite drops. [] when the push stays fast-forward-only."""
    if branch != "gamma" or not head_is_candidate(candidate_tip(), head):
        return []
    ref = f"refs/remotes/{remote}/{branch}"
    try:
        git("fetch", "--quiet", remote, f"+refs/heads/{branch}:{ref}")
        old = git("rev-parse", ref)
    except subprocess.CalledProcessError:
        return []  # no such branch on the remote yet: a plain push creates it
    if subprocess.run(["git", "merge-base", "--is-ancestor", old, head]).returncode == 0:
        return []  # a fast-forward, nothing to rewrite
    dropped = git("log", "--oneline", f"{head}..{old}").splitlines()
    print(f"Release candidate: rewriting {remote}/{branch} ({old[:10]}), dropping {len(dropped)} commit(s):")
    for line in dropped:
        print(f"  {line}")
    return [f"--force-with-lease={branch}:{old}"]


def push(remote: str, branch: str, release: bool) -> None:
    if git("status", "--porcelain", "--untracked-files=no"):
        sys.exit("Commit your changes first.")
    if release:
        import perf_stamp  # here only: the pre-push hook runs this file without it
        if problem := perf_stamp.refusal(git("rev-parse", "--show-toplevel")):
            sys.exit(problem)
    head = git("rev-parse", "HEAD")
    tags = remote_tags(remote)
    current = version_at(head)
    kind = RELEASE if release else TEST
    refspecs = [f"HEAD:refs/heads/{branch}"]
    new_tag = None
    # A version names exactly one commit: only a commit that IS the tagged one goes as it is (a second
    # branch, a rerun). Any other commit, even with the same mod, takes the next free number.
    # A release always gets a release number.
    local_tags = git("tag", "--list").splitlines()
    tagged = tags.get(current) or (git("rev-parse", f"refs/tags/{current}^{{commit}}") if current in local_tags else "")
    if current in tags and current in local_tags and tags[current] != git("rev-parse", f"refs/tags/{current}^{{commit}}"):
        tagged = ""  # local and remote disagree about this name: it is taken, never reuse it
    kept = tagged == head and (not release or kind.match(current))
    if tagged == head and current not in tags:
        refspecs.append(f"refs/tags/{current}")  # tagged here already, never pushed: push the tag as it is
    if not kept:
        new_tag = next_version(set(tags) | set(local_tags), release)
        with open(MANIFEST, encoding="utf-8", newline="") as f:
            text = f.read()
        text, found = re.subn(r'("version"\s*:\s*")[^"]*(")', rf"\g<1>{new_tag}\g<2>", text, count=1)
        if not found:
            sys.exit(f"No version in {MANIFEST}.")
        if new_tag != current:
            with open(MANIFEST, "w", encoding="utf-8", newline="") as f:
                f.write(text)
            git("commit", "--quiet", "-m", f"Version {new_tag}", "--", MANIFEST)
        git("tag", new_tag)
        refspecs.append(f"refs/tags/{new_tag}")
    # Atomic: if someone else took the number meanwhile, the branch doesn't move either.
    lease = candidate_lease(remote, branch, head)
    if subprocess.run(["git", "push", "--atomic", *lease, remote, *refspecs]).returncode:
        if new_tag:
            git("tag", "--delete", new_tag)
        sys.exit("Push failed. Nothing changed on the remote; fix the cause and run this again.")
    print(f"Pushed {branch} as {new_tag or current}.")


def main(argv=None) -> None:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = parser.add_subparsers(dest="command", required=True)
    p = sub.add_parser("push")
    p.add_argument("branch")
    p.add_argument("--release", action="store_true")
    p.add_argument("--remote", default="origin")
    h = sub.add_parser("hook")
    h.add_argument("remote")
    args = parser.parse_args(argv)
    if args.command == "push":
        push(args.remote, args.branch, args.release)
        return
    problems = check(args.remote, sys.stdin.read().splitlines())
    if problems:
        sys.exit("\n".join(["Push refused: every pushed mod change needs its own version.", *problems,
                            "Use: python tools/version.py push <branch>"]))


if __name__ == "__main__":
    main()
