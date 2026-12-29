#!/usr/bin/env python3
"""Check whether the exact commit pushed to main already passed a full CI run.

Used by the `already-green` job in `.github/workflows/ci.yml` on `push` to `main`
so that fast-forwarding a PR commit that just passed CI does not repeat 10+ minutes
of identical test runs.

Only returns `skip=true` when another completed `ci.yml` run for the exact same
`head_sha` in this repository concluded `success` AND actually executed the `build`
and `ci` jobs (preventing skip-chaining from a prior skipped run).
"""

from __future__ import annotations

import argparse
import json
import os
import sys
import urllib.error
import urllib.parse
import urllib.request
from typing import Any


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", default=os.environ.get("REPO", ""), help="owner/repo")
    parser.add_argument("--sha", default=os.environ.get("COMMIT_SHA", ""), help="Exact commit SHA")
    parser.add_argument(
        "--current-run-id",
        type=int,
        default=int(os.environ.get("CURRENT_RUN_ID", "0")),
        help="Current workflow run ID to exclude",
    )
    parser.add_argument("--workflow", default="ci.yml", help="Workflow filename")
    parser.add_argument("--github-output", default=os.environ.get("GITHUB_OUTPUT", ""))
    parser.add_argument("--summary-file", default=os.environ.get("GITHUB_STEP_SUMMARY", ""))
    return parser.parse_args()


def api_get(path: str, token: str) -> dict[str, Any]:
    url = f"https://api.github.com{path}"
    req = urllib.request.Request(
        url,
        headers={
            "Accept": "application/vnd.github+json",
            "Authorization": f"Bearer {token}",
            "X-GitHub-Api-Version": "2022-11-28",
            "User-Agent": "goodb-ci-already-green",
        },
    )
    with urllib.request.urlopen(req, timeout=30) as resp:
        return json.loads(resp.read().decode("utf-8"))


def is_eligible_run(run: dict[str, Any], repo: str, sha: str, current_run_id: int) -> bool:
    if run.get("id") == current_run_id:
        return False
    if run.get("head_sha") != sha:
        return False
    if run.get("status") != "completed" or run.get("conclusion") != "success":
        return False

    event = run.get("event")
    if event == "push":
        return run.get("head_branch") == "main"

    if event == "pull_request":
        head_repo = (run.get("head_repository") or {}).get("full_name")
        if head_repo != repo:
            return False
        prs = run.get("pull_requests") or []
        if prs and not any((pr.get("base") or {}).get("ref") == "main" for pr in prs):
            return False
        return True

    return False


def run_executed_full_ci(jobs: list[dict[str, Any]]) -> bool:
    by_name = {j.get("name"): j.get("conclusion") for j in jobs}
    if by_name.get("build") != "success":
        return False
    if by_name.get("ci") != "success":
        return False
    bad = {"failure", "cancelled", "timed_out", "action_required"}
    if any(j.get("conclusion") in bad for j in jobs):
        return False
    return True


def find_verified_run(args: argparse.Namespace, token: str) -> dict[str, Any] | None:
    """The earlier run that did the full CI for this commit, if there is one."""
    query = urllib.parse.urlencode(
        {"head_sha": args.sha, "status": "completed", "per_page": 30}
    )
    runs_data = api_get(
        f"/repos/{args.repo}/actions/workflows/{args.workflow}/runs?{query}",
        token,
    )

    for run in runs_data.get("workflow_runs", []):
        if not is_eligible_run(run, args.repo, args.sha, args.current_run_id):
            continue

        jobs_data = api_get(
            f"/repos/{args.repo}/actions/runs/{run['id']}/jobs?per_page=100",
            token,
        )
        if run_executed_full_ci(jobs_data.get("jobs", [])):
            return run

    return None


def write_outputs(output_path: str, skip: bool, run_id: str, run_url: str) -> None:
    lines = [
        f"skip={'true' if skip else 'false'}",
        f"verified_run_id={run_id}",
        f"verified_run_url={run_url}",
    ]
    if output_path:
        with open(output_path, "a", encoding="utf-8") as fh:
            fh.write("\n".join(lines) + "\n")
    for line in lines:
        print(line)


def main() -> int:
    args = parse_args()
    token = os.environ.get("GH_TOKEN") or os.environ.get("GITHUB_TOKEN") or ""
    if not token:
        print("ERROR: GH_TOKEN or GITHUB_TOKEN is required.", file=sys.stderr)
        return 1
    if not args.repo or not args.sha:
        print("ERROR: --repo and --sha are required.", file=sys.stderr)
        return 1

    try:
        run = find_verified_run(args, token)
    except Exception as error:  # Whatever goes wrong while asking, the answer is to run the CI.
        reason = " ".join(f"{type(error).__name__}: {error}".split())
        print(f"::warning::Could not look for an earlier CI run ({reason}); running full CI.")
        write_outputs(args.github_output, False, "", "")
        return 0

    if run is None:
        print(f"No prior full green CI run found for commit {args.sha}; running full CI.")
        write_outputs(args.github_output, False, "", "")
        return 0

    run_id = str(run["id"])
    url = run.get("html_url", "")
    msg = (
        f"Commit `{args.sha}` already passed a full CI run "
        f"(#{run_id}, event `{run.get('event')}`): {url}. Skipping duplicate jobs."
    )
    print(msg)
    if args.summary_file:
        with open(args.summary_file, "a", encoding="utf-8") as fh:
            fh.write(f"### Skipped redundant main run\n\n{msg}\n")
    write_outputs(args.github_output, True, run_id, url)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
