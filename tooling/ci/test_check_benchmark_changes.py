"""Unit tests for tooling/ci/check-benchmark-changes.py."""

from __future__ import annotations

import argparse
import importlib.util
import sys
import unittest
from pathlib import Path
from unittest import mock

SCRIPT_PATH = Path(__file__).with_name("check-benchmark-changes.py")
SPEC = importlib.util.spec_from_file_location("check_benchmark_changes", SCRIPT_PATH)
assert SPEC is not None and SPEC.loader is not None
MOD = importlib.util.module_from_spec(SPEC)
sys.modules[SPEC.name] = MOD
SPEC.loader.exec_module(MOD)


class TouchesBenchmarksTests(unittest.TestCase):
    def test_matches_sqlite_benchmark_project_and_schema(self) -> None:
        self.assertTrue(MOD.touches_benchmarks(["tests/Goodb.Benchmarks/schema/bench.goql"]))
        self.assertTrue(MOD.touches_benchmarks(["tests/Goodb.Benchmarks/Benchmarks/ReadByKeyBenchmarks.cs"]))

    def test_matches_postgresql_benchmark_project_and_schema(self) -> None:
        self.assertTrue(MOD.touches_benchmarks(["tests/Goodb.Benchmarks.PostgreSql/schema/bench.goql"]))
        self.assertTrue(MOD.touches_benchmarks(["tests/Goodb.Benchmarks.PostgreSql/Operations/ReadByKey.cs"]))

    def test_matches_first_call_and_tooling_benchmarks(self) -> None:
        self.assertTrue(MOD.touches_benchmarks(["tests/Goodb.Benchmarks.FirstCall/Goodb/Program.cs"]))
        self.assertTrue(MOD.touches_benchmarks(["tests/Goodb.Benchmarks.Shared/Verification/Canonical.cs"]))
        self.assertTrue(MOD.touches_benchmarks(["tooling/benchmarks/run-all.sh"]))
        self.assertTrue(MOD.touches_benchmarks(["Directory.Packages.props"]))
        self.assertTrue(MOD.touches_benchmarks(["tests/Directory.Build.props"]))

    def test_ignores_unrelated_changes(self) -> None:
        self.assertFalse(
            MOD.touches_benchmarks(
                [
                    "src/Goodb.Core/Persistence/Session.cs",
                    "docs/guides/queries.md",
                    "tests/Goodb.Core.Tests/SessionTests.cs",
                    "docs/benchmarks/index.md",
                ]
            )
        )


class ShouldRunTests(unittest.TestCase):
    @staticmethod
    def _args(**overrides: str) -> argparse.Namespace:
        defaults = {
            "repo": "danfma/goodb",
            "event": "pull_request",
            "pr_number": "67",
            "before": "",
            "sha": "abc123",
            "github_output": "",
        }
        defaults.update(overrides)
        return argparse.Namespace(**defaults)

    def test_pr_skips_when_no_benchmark_files_changed(self) -> None:
        with mock.patch.object(MOD, "fetch_pr_files", return_value=["src/Goodb.Core/Session.cs"]):
            run, _ = MOD.should_run(self._args(), "token")
        self.assertFalse(run)

    def test_pr_runs_when_benchmark_schema_changed(self) -> None:
        with mock.patch.object(
            MOD,
            "fetch_pr_files",
            return_value=["README.md", "tests/Goodb.Benchmarks.PostgreSql/schema/bench.goql"],
        ):
            run, _ = MOD.should_run(self._args(), "token")
        self.assertTrue(run)

    def test_push_skips_when_unrelated(self) -> None:
        with mock.patch.object(MOD, "fetch_push_files", return_value=["docs/index.md"]):
            run, _ = MOD.should_run(self._args(event="push", before="111", pr_number=""), "token")
        self.assertFalse(run)

    def test_push_falls_back_when_compare_is_truncated_at_300_files(self) -> None:
        truncated = {"files": [{"filename": f"src/File{i}.cs"} for i in range(300)]}
        with mock.patch.object(MOD, "api_get", return_value=truncated):
            run, _ = MOD.should_run(self._args(event="push", before="111", pr_number=""), "token")
        self.assertTrue(run)

    def test_pr_falls_back_when_api_returns_non_list(self) -> None:
        with mock.patch.object(MOD, "api_get", return_value={"message": "unexpected"}):
            run, _ = MOD.should_run(self._args(), "token")
        self.assertTrue(run)

    def test_fails_safe_to_run_on_api_error(self) -> None:
        with mock.patch.object(MOD, "fetch_pr_files", side_effect=TimeoutError("boom")):
            run, _ = MOD.should_run(self._args(), "token")
        self.assertTrue(run)


if __name__ == "__main__":
    unittest.main()
