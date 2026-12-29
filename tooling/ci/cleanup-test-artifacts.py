#!/usr/bin/env python3
"""Delete temporary test-result artifacts of the current CI run after the gate passes.

Used as the final step of the `ci` job in `.github/workflows/ci.yml` (under
`if: success() && steps.gate.outputs.skipped != 'true'`). Inter-job artifacts
(`expected-tests`, `test-trx-*`) must be uploaded during the run so the coverage
gate can verify all shards and so failed runs can be rerun; once the run turns
green, removing them — along with any `test-reports-*` left by an earlier failed
attempt before a green rerun — leaves zero test-result artifacts behind while
preserving non-test artifacts such as `docs-site`.

Best-effort: on fork pull requests (read-only GITHUB_TOKEN, HTTP 403) or
transient GitHub API errors, logs a `::warning::` and exits 0 so cleanup never
breaks a green CI gate.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import sys
import urllib.error
import urllib.parse
import urllib.request
from typing import Any

PER_PAGE = 100
REPO_SEGMENT_PATTERN = re.compile(r"\A[A-Za-z0-9_.-]+\Z")


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", default=os.environ.get("REPO", ""), help="owner/repo")
    parser.add_argument(
        "--run-id",
        default=os.environ.get("RUN_ID", ""),
        help="Workflow run ID whose test artifacts should be removed",
    )
    return parser.parse_args()


def is_valid_repo(repo: str) -> bool:
    parts = repo.split("/")
    if len(parts) != 2:
        return False
    return all(
        REPO_SEGMENT_PATTERN.fullmatch(part) is not None and part not in {".", ".."}
        for part in parts
    )


def parse_positive_int(raw: str) -> int | None:
    if not raw or not raw.isdigit():
        return None
    value = int(raw)
    return value if value > 0 else None


def is_exact_int(value: object) -> bool:
    return isinstance(value, int) and not isinstance(value, bool)


def is_test_artifact(name: str) -> bool:
    return (
        name == "expected-tests"
        or name.startswith("test-trx-")
        or name.startswith("test-reports-")
    )


def api_headers(token: str) -> dict[str, str]:
    return {
        "Accept": "application/vnd.github+json",
        "Authorization": f"Bearer {token}",
        "X-GitHub-Api-Version": "2022-11-28",
        "User-Agent": "goodb-ci-cleanup-test-artifacts",
    }


def api_get(path: str, token: str) -> dict[str, Any]:
    url = f"https://api.github.com{path}"
    req = urllib.request.Request(url, headers=api_headers(token), method="GET")
    with urllib.request.urlopen(req, timeout=30) as resp:
        data = json.loads(resp.read().decode("utf-8"))
    if not isinstance(data, dict):
        raise ValueError(f"Expected JSON object from {path}, got {type(data).__name__}")
    return data


def api_delete(path: str, token: str) -> None:
    url = f"https://api.github.com{path}"
    req = urllib.request.Request(url, headers=api_headers(token), method="DELETE")
    with urllib.request.urlopen(req, timeout=30):
        pass


def list_run_artifacts(repo: str, run_id: int, token: str) -> list[dict[str, Any]]:
    collected: list[dict[str, Any]] = []
    page = 1
    while True:
        query = urllib.parse.urlencode({"per_page": PER_PAGE, "page": page})
        data = api_get(f"/repos/{repo}/actions/runs/{run_id}/artifacts?{query}", token)
        batch = data.get("artifacts")
        if not isinstance(batch, list):
            raise ValueError("Expected 'artifacts' list in GitHub API response")
        collected.extend(batch)
        total_count = data.get("total_count")
        if len(batch) < PER_PAGE:
            break
        if is_exact_int(total_count) and len(collected) >= total_count:
            break
        page += 1
    return collected


def cleanup_artifacts(repo: str, run_id: int, token: str) -> tuple[int, int, int]:
    """Delete matching non-expired test artifacts for a run.

    Returns `(deleted_count, kept_non_test_count, skipped_count)`.
    """
    artifacts = list_run_artifacts(repo, run_id, token)
    deleted = 0
    kept = 0
    skipped = 0

    for artifact in artifacts:
        if not isinstance(artifact, dict):
            skipped += 1
            continue
        name = artifact.get("name")
        artifact_id = artifact.get("id")
        if (
            not isinstance(name, str)
            or not is_exact_int(artifact_id)
            or artifact_id <= 0
            or artifact.get("expired") is True
        ):
            skipped += 1
            continue
        if not is_test_artifact(name):
            kept += 1
            continue

        try:
            api_delete(f"/repos/{repo}/actions/artifacts/{artifact_id}", token)
            deleted += 1
        except urllib.error.HTTPError as error:
            if error.code == 404:
                error.close()
                continue
            raise

    return deleted, kept, skipped


def format_error(error: Exception) -> str:
    return " ".join(f"{type(error).__name__}: {error}".split())


def main() -> int:
    args = parse_args()
    token = os.environ.get("GH_TOKEN") or os.environ.get("GITHUB_TOKEN") or ""
    if not token:
        print("::warning::Skipping test artifact cleanup: GH_TOKEN or GITHUB_TOKEN is not set.")
        return 0

    run_id = parse_positive_int(args.run_id)
    if not is_valid_repo(args.repo) or run_id is None:
        print(
            "ERROR: valid --repo (owner/repo) and positive --run-id are required.",
            file=sys.stderr,
        )
        return 1

    try:
        deleted, kept, skipped = cleanup_artifacts(args.repo, run_id, token)
    except urllib.error.HTTPError as error:
        try:
            if error.code == 403:
                print(
                    "::warning::Could not delete test artifacts (HTTP 403, likely a fork pull request "
                    "with a read-only token); artifacts will expire automatically."
                )
                return 0
            print(
                f"::warning::Could not delete test artifacts ({format_error(error)}); "
                "artifacts will expire automatically."
            )
            return 0
        finally:
            error.close()
    except Exception as error:
        print(
            f"::warning::Could not delete test artifacts ({format_error(error)}); "
            "artifacts will expire automatically."
        )
        return 0

    print(
        f"Deleted {deleted} test artifact(s) from run #{run_id} "
        f"(kept {kept} non-test, skipped {skipped} expired/invalid)."
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
