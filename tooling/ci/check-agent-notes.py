#!/usr/bin/env python3
"""Check the notes that agents read: `AGENTS.md`, what imports it, and the pages of `contributing/`.

Fails if:
  - `AGENTS.md` is longer than an agent reads whole and follows;
  - `CLAUDE.md` or `GEMINI.md` does not import it;
  - a path that one of the notes names does not exist: the target of a link, from the folder of its page, or a path in
    code, from the root of the repository. Of one in code with a placeholder (`<name>` or `*`), what stands before it.
"""

from __future__ import annotations

import argparse
import re
import sys
from collections.abc import Iterator
from pathlib import Path

MOST_LINES = 120
MOST_BYTES = 10 * 1024

NOTES = "AGENTS.md"
IMPORTED_BY = ("CLAUDE.md", "GEMINI.md")

_LINK = re.compile(r"\]\(([^)\s]+)\)")
_CODE = re.compile(r"`([^`]+)`")
_PATH = re.compile(r"\.?\w[\w.-]*(/[\w.<>*-]+)+/?")
_FILE = re.compile(r"[\w.-]+\.(json|md|props|sh|slnx|targets|txt|yml)")
_PLACEHOLDER = re.compile(r"[<*]")


def problems_of(root: Path) -> list[str]:
    if not (root / NOTES).exists():
        return [f"{NOTES}: does not exist"]

    notes = (root / NOTES).read_bytes()
    lines = len(notes.splitlines())
    problems = []

    if lines > MOST_LINES:
        problems.append(f"{NOTES}: {lines} lines, and {MOST_LINES} are the most")

    if len(notes) > MOST_BYTES:
        problems.append(f"{NOTES}: {len(notes)} bytes, and {MOST_BYTES} are the most")

    problems += [
        f"{name}: no line that is '@{NOTES}'" for name in IMPORTED_BY if not _imports(root / name)
    ]

    pages = [root / NOTES, *sorted((root / "contributing").rglob("*.md"))]

    return problems + [
        f"{page.relative_to(root).as_posix()}:{line}: '{written}' does not exist"
        for page in pages
        for line, written, path in _paths_of(page, root)
        if not path.exists()
    ]


def _imports(file: Path) -> bool:
    return file.exists() and f"@{NOTES}" in file.read_text(encoding="utf-8").splitlines()


def _paths_of(page: Path, root: Path) -> Iterator[tuple[int, str, Path]]:
    """Each path of a page: its line, as it is written, and where it has to be."""
    is_code = False

    for number, line in enumerate(page.read_text(encoding="utf-8").splitlines(), start=1):
        if line.lstrip().startswith("```"):
            is_code = not is_code
            continue

        if not is_code:
            for target in _LINK.findall(_CODE.sub("", line)):
                path = target.partition("#")[0]

                if path and ":" not in path:
                    yield number, path, page.parent / path

        for code in [line] if is_code else _CODE.findall(line):
            for word in code.split():
                if _PATH.fullmatch(word) or _FILE.fullmatch(word):
                    yield number, word, root / _known_part(word)


def _known_part(path: str) -> str:
    placeholder = _PLACEHOLDER.search(path)

    return path if placeholder is None else path[: placeholder.start()].rpartition("/")[0]


def main(arguments: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[2])
    problems = problems_of(parser.parse_args(arguments).root)

    for problem in problems:
        print(f"::error::{problem}", file=sys.stderr)

    if not problems:
        print(f"{NOTES} is within its limits, and every path of the notes exists.")

    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
