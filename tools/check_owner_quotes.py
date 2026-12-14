"""
tools/check_owner_quotes.py - Keep the repo owner's private words out of this public repo.

Comments, docs, commit-ready text and data notes state the rule or the reason. They never
quote, paraphrase, date or attribute what the owner said. Run by githooks/pre-commit (staged
files) and githooks/pre-push (every tracked file), next to tools/check_secrets.py.

    python tools/check_owner_quotes.py --staged   # pre-commit: staged files
    python tools/check_owner_quotes.py            # pre-push: all tracked files

Exit status is 1, with file:line for each hit, when:

    * the word "owner" stands within 40 characters before a double quote or a date
      (YYYY-MM-DD), or is followed by said / asked / added / wants / wrote / confirmed /
      picked / ruled / approved / called / chose / ruling / draft, or
    * a line says something was approved by, given by, awaiting or for the owner, or
    * TUNING.md (the local-only tuning log) is tracked or staged.

Code that merely has an owner (a variable `owner`, `.Owner`, `OwnerRule`, the logged value
"owner-rule") is not matched: the word must stand alone and not be followed by a hyphen.
There is no allow-list; reword the line.
"""

import re
import subprocess
import sys
from pathlib import Path

WORD = r"(?<![\w.])[Oo]wner(?:'s)?(?![\w-])"
PATTERNS = [
    re.compile(WORD + r".{0,40}?(?:\"|\d{4}-\d\d-\d\d)", re.I),
    re.compile(WORD + r"\s+(?:said|asked|added|wants?|wrote|confirmed|picked|ruled|approved|called|chose|OK'd|ruling|rulings|draft)\b", re.I),
    re.compile(r"\b(?:approved by|given by|awaiting|for|to) the owner\b", re.I),
    re.compile(r"\bthe owner'?s? (?:words|rulings?|draft)\b", re.I),
]
SELF = {"tools/check_owner_quotes.py", "tools/test_check_owner_quotes.py"}
FORBIDDEN_TRACKED = ("TUNING.md",)


def scan_text(path: str, text: str) -> list[str]:
    problems = []
    for lineno, line in enumerate(text.splitlines(), start=1):
        if any(p.search(line) for p in PATTERNS):
            problems.append(f"{path}:{lineno}: owner quote: {line.strip()[:120]}")
    return problems


def git_list(*args: str) -> list[str]:
    out = subprocess.run(["git", *args, "-z"], capture_output=True, check=True).stdout
    return [p for p in out.decode("utf-8").split("\0") if p]


def read(path: str, staged: bool) -> str | None:
    if staged:
        got = subprocess.run(["git", "show", f":{path}"], capture_output=True)
        if got.returncode != 0:
            return None
        data = got.stdout
    else:
        p = Path(path)
        if not p.is_file():
            return None
        data = p.read_bytes()
    if b"\0" in data[:8000]:
        return None
    return data.decode("utf-8", "replace")


def check_files(files: list[str], staged: bool) -> list[str]:
    problems = [f"{f}: internal tuning log must stay untracked (it is in .gitignore)"
                for f in files if f in FORBIDDEN_TRACKED]
    for f in files:
        if f in SELF or f in FORBIDDEN_TRACKED:
            continue
        text = read(f, staged)
        if text is not None:
            problems += scan_text(f, text)
    return problems


def main() -> int:
    staged = "--staged" in sys.argv
    files = (git_list("diff", "--cached", "--name-only", "--diff-filter=ACMR") if staged
             else git_list("ls-files"))
    problems = check_files(files, staged)
    if problems:
        print("Owner's words must stay out of this public repo:", file=sys.stderr)
        for problem in problems:
            print(f"  {problem}", file=sys.stderr)
        print("\nState the rule or the reason instead: no quote, paraphrase, date or attribution.",
              file=sys.stderr)
        return 1
    scope = "staged files" if staged else "tracked files"
    print(f"check_owner_quotes: {len(files)} {scope} clean.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
