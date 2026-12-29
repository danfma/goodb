#!/usr/bin/env python3
"""Determine whether CI should run the BenchmarkDotNet dry-run smoke steps.

Returns `run=true` when the pull request (or push) changes the benchmark projects,
their schemas, or `tooling/benchmarks/`. Fails safe to `run=true` if the GitHub API
cannot be reached or returns an unexpected response, and `run=false` otherwise.
"""

from __future__ import annotations

import argparse
import json
import os
import sys
import urllib.error
import urllib.request
from typing import Any

BENCHMARK_PREFIXES = (
    "tests/Goodb.Benchmarks/",
    "tests/Goodb.Benchmarks.PostgreSql/",
    "tests/Goodb.Benchmarks.FirstCall/",
    "tests/Goodb.Benchmarks.Shared/",
    "tooling/benchmarks/",
)

BENCHMARK_FILES = ("Directory.Packages.props", "tests/Directory.Build.props")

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
    """Return True if any changed path belongs to the benchmarks, their schemas, packages, or tooling/benchmarks."""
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


def fetch_pr_files(repo: str, pr_number: str, token: str) -> list[str] | None:
    files: list[str] = []
    page = 1
    while True:
        data = api_get(f"/repos/{repo}/pulls/{pr_number}/files?per_page=100&page={page}", token)
        if not isinstance(data, list):
            return None
        if not data:
            break
        files.extend(str(item.get("filename", "")) for item in data if isinstance(item, dict))
        if len(data) < 100:
            break
        page += 1
    return files


def fetch_push_files(repo: str, before: str, sha: str, token: str) -> list[str] | None:
    if not before or before == ZERO_SHA or not sha:
        return None
    data = api_get(f"/repos/{repo}/compare/{before}...{sha}", token)
    raw = data.get("files") if isinstance(data, dict) else None
    if not isinstance(raw, list) or len(raw) >= COMPARE_FILES_LIMIT:
        return None
    return [str(item.get("filename", "")) for item in raw if isinstance(item, dict)]


def should_run(args: argparse.Namespace, token: str) -> tuple[bool, str]:
    if not args.repo or not token:
        return True, "missing repository or token; running benchmark smokes as fallback"

    try:
        if args.event == "pull_request" and args.pr_number:
            files = fetch_pr_files(args.repo, args.pr_number, token)
            if files is None:
                return True, f"PR #{args.pr_number} file list unavailable; running benchmark smokes as fallback"
            if touches_benchmarks(files):
                return True, f"PR #{args.pr_number} touches benchmark paths"
            return False, f"PR #{args.pr_number} does not touch benchmarks, schemas, or tooling/benchmarks"

        if args.event == "push":
            files = fetch_push_files(args.repo, args.before, args.sha, token)
            if files is None:
                return True, "push compare range unavailable; running benchmark smokes as fallback"
            if touches_benchmarks(files):
                return True, "push touches benchmark paths"
            return False, "push does not touch benchmarks, schemas, or tooling/benchmarks"

        return False, f"event '{args.event}' does not trigger benchmark smokes"
    except (urllib.error.URLError, TimeoutError, ValueError, KeyError) as exc:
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
