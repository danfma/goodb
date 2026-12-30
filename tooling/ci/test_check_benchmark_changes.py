"""Unit tests for tooling/ci/check-benchmark-changes.py."""

from __future__ import annotations

import argparse
import http.client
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

    def test_pr_runs_when_a_file_was_renamed_out_of_the_benchmarks(self) -> None:
        renamed = [{"filename": "src/Moved.cs", "previous_filename": "tests/Goodb.Benchmarks/Moved.cs"}]
        with mock.patch.object(MOD, "api_get", return_value=renamed):
            run, _ = MOD.should_run(self._args(), "token")
        self.assertTrue(run)

    def test_push_runs_when_a_file_was_renamed_out_of_the_benchmarks(self) -> None:
        renamed = {"files": [{"filename": "src/Moved.cs", "previous_filename": "tooling/benchmarks/Moved.cs"}]}
        with mock.patch.object(MOD, "api_get", return_value=renamed):
            run, _ = MOD.should_run(self._args(event="push", before="111", pr_number=""), "token")
        self.assertTrue(run)

    def test_pr_falls_back_when_the_list_reaches_3000_files(self) -> None:
        def page(path: str, _token: str) -> list[dict[str, str]]:
            number = int(path.rsplit("=", 1)[1])
            return [{"filename": f"src/File{number}-{i}.cs"} for i in range(100)] if number <= 30 else []

        with mock.patch.object(MOD, "api_get", side_effect=page):
            run, _ = MOD.should_run(self._args(), "token")
        self.assertTrue(run)

    def test_pr_skips_when_a_full_list_is_below_the_limit(self) -> None:
        def page(path: str, _token: str) -> list[dict[str, str]]:
            number = int(path.rsplit("=", 1)[1])
            count = 100 if number <= 29 else 99
            return [{"filename": f"src/File{number}-{i}.cs"} for i in range(count)]

        with mock.patch.object(MOD, "api_get", side_effect=page):
            run, _ = MOD.should_run(self._args(), "token")
        self.assertFalse(run)

    def test_other_events_and_a_pr_without_number_run(self) -> None:
        for event, number in (("merge_group", ""), ("workflow_dispatch", ""), ("", ""), ("pull_request", "")):
            with self.subTest(event=event, number=number):
                run, _ = MOD.should_run(self._args(event=event, pr_number=number), "token")
                self.assertTrue(run)

    def test_runs_when_an_item_cannot_be_read(self) -> None:
        unreadable = (
            "src/A.cs",
            {},
            {"filename": ""},
            {"filename": 1},
            {"filename": "src/A.cs", "previous_filename": 1},
        )
        for item in unreadable:
            with self.subTest(item=item):
                with mock.patch.object(MOD, "api_get", return_value=[item]):
                    run, _ = MOD.should_run(self._args(), "token")
                self.assertTrue(run)
                with mock.patch.object(MOD, "api_get", return_value={"files": [item]}):
                    run, _ = MOD.should_run(self._args(event="push", before="111", pr_number=""), "token")
                self.assertTrue(run)

    def test_runs_when_the_list_of_changed_files_is_empty(self) -> None:
        with mock.patch.object(MOD, "api_get", return_value=[]):
            run, _ = MOD.should_run(self._args(), "token")
        self.assertTrue(run)
        with mock.patch.object(MOD, "api_get", return_value={"files": []}):
            run, _ = MOD.should_run(self._args(event="push", before="111", pr_number=""), "token")
        self.assertTrue(run)

    def test_runs_on_an_unexpected_exception(self) -> None:
        with mock.patch.object(MOD, "api_get", side_effect=http.client.IncompleteRead(b"")):
            run, _ = MOD.should_run(self._args(), "token")
        self.assertTrue(run)

    def test_a_change_of_the_check_or_of_the_workflow_runs(self) -> None:
        self.assertTrue(MOD.touches_benchmarks(["tooling/ci/check-benchmark-changes.py"]))
        self.assertTrue(MOD.touches_benchmarks([".github/workflows/ci.yml"]))


if __name__ == "__main__":
    unittest.main()
