#!/usr/bin/env python3
"""Determine whether CI should run the BenchmarkDotNet dry-run smoke steps.

Returns `run=true` when the pull request (or push) changes the benchmark projects,
their schemas, `tooling/benchmarks/`, this script or the CI workflow. Returns `run=false`
only when the full list of changed files was read and none of them is one of those.
Everything else runs: another event, an API that cannot be reached, a list that may be
cut or empty, or an answer that is not as expected.
"""

from __future__ import annotations

import argparse
import json
import os
import sys
import urllib.request
from typing import Any

BENCHMARK_PREFIXES = (
    "tests/Goodb.Benchmarks/",
    "tests/Goodb.Benchmarks.PostgreSql/",
    "tests/Goodb.Benchmarks.FirstCall/",
    "tests/Goodb.Benchmarks.Shared/",
    "tooling/benchmarks/",
)

BENCHMARK_FILES = (
    "Directory.Packages.props",
    "tests/Directory.Build.props",
    "tooling/ci/check-benchmark-changes.py",
    ".github/workflows/ci.yml",
)

# GitHub's pull request files API gives at most 3000 files.
PR_FILES_LIMIT = 3000

# GitHub's compare API caps the returned `files` list at 300 entries without pagination.
COMPARE_FILES_LIMIT = 300

ZERO_SHA = "0" * 40


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", default=os.environ.get("REPO", ""), help="owner/repo")
    parser.add_argument("--event", default=os.environ.get("EVENT_NAME", ""), help="GitHub event name")
    parser.add_argument("--pr-number", default=os.environ.get("PR_NUMBER", ""), help="Pull request number")
    parser.add_argument("--before", default=os.environ.get("BEFORE_SHA", ""), help="Push before SHA")
    parser.add_argument("--sha", default=os.environ.get("COMMIT_SHA", ""), help="Current commit SHA")
    parser.add_argument("--github-output", default=os.environ.get("GITHUB_OUTPUT", ""))
    return parser.parse_args()


def touches_benchmarks(paths: list[str]) -> bool:
    """Return True if any changed path belongs to the benchmarks, their packages, tooling, or CI check."""
    for path in paths:
        normalized = path.replace("\\", "/").lstrip("/")
        if normalized in BENCHMARK_FILES or any(normalized.startswith(prefix) for prefix in BENCHMARK_PREFIXES):
            return True
    return False


def api_get(path: str, token: str) -> Any:
    url = f"https://api.github.com{path}"
    req = urllib.request.Request(
        url,
        headers={
            "Accept": "application/vnd.github+json",
            "Authorization": f"Bearer {token}",
            "X-GitHub-Api-Version": "2022-11-28",
            "User-Agent": "goodb-ci-benchmark-changes",
        },
    )
    with urllib.request.urlopen(req, timeout=30) as resp:
        return json.loads(resp.read().decode("utf-8"))


def changed_paths(items: list[Any]) -> list[str] | None:
    """The paths of the items, with the old path of a renamed file. None if an item cannot be read."""
    paths: list[str] = []
    for item in items:
        if not isinstance(item, dict):
            return None
        filename = item.get("filename")
        previous = item.get("previous_filename")
        if not isinstance(filename, str) or not filename:
            return None
        if previous is not None and not isinstance(previous, str):
            return None
        paths.append(filename)
        if previous:
            paths.append(previous)
    return paths


def fetch_pr_files(repo: str, pr_number: str, token: str) -> list[str] | None:
    items: list[Any] = []
    page = 1
    while True:
        data = api_get(f"/repos/{repo}/pulls/{pr_number}/files?per_page=100&page={page}", token)
        if not isinstance(data, list):
            return None
        items.extend(data)
        if len(items) >= PR_FILES_LIMIT:
            return None
        if len(data) < 100:
            break
        page += 1
    return changed_paths(items) or None


def fetch_push_files(repo: str, before: str, sha: str, token: str) -> list[str] | None:
    if not before or before == ZERO_SHA or not sha:
        return None
    data = api_get(f"/repos/{repo}/compare/{before}...{sha}", token)
    raw = data.get("files") if isinstance(data, dict) else None
    if not isinstance(raw, list) or len(raw) >= COMPARE_FILES_LIMIT:
        return None
    return changed_paths(raw) or None


def should_run(args: argparse.Namespace, token: str) -> tuple[bool, str]:
    if not args.repo or not token:
        return True, "missing repository or token; running benchmark smokes as fallback"

    try:
        if args.event == "pull_request" and args.pr_number:
            files = fetch_pr_files(args.repo, args.pr_number, token)
            subject = f"PR #{args.pr_number}"
        elif args.event == "push":
            files = fetch_push_files(args.repo, args.before, args.sha, token)
            subject = "push"
        else:
            return True, f"event '{args.event}' has no list of changed files; running benchmark smokes as fallback"

        if files is None:
            return True, f"{subject} file list unavailable, incomplete or empty; running benchmark smokes as fallback"
        if touches_benchmarks(files):
            return True, f"{subject} touches benchmark paths"
        return False, f"{subject} does not touch benchmarks, schemas, or tooling/benchmarks"
    # Any failure here must run the smokes: a skip needs a list that was read in full.
    except Exception as exc:  # noqa: BLE001
        return True, f"GitHub API check failed ({exc}); running benchmark smokes as fallback"


def write_output(output_path: str, run: bool) -> None:
    line = f"run={'true' if run else 'false'}\n"
    if output_path:
        with open(output_path, "a", encoding="utf-8") as fh:
            fh.write(line)
    else:
        sys.stdout.write(line)


def main() -> int:
    args = parse_args()
    token = os.environ.get("GH_TOKEN", "")
    run, reason = should_run(args, token)
    print(f"Benchmark dry-run smoke: {'RUN' if run else 'SKIP'} ({reason})")
    write_output(args.github_output, run)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
