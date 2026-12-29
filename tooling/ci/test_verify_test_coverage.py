import contextlib
import importlib.util
import io
import json
import tempfile
import unittest
from pathlib import Path
from unittest import mock
from xml.sax.saxutils import quoteattr

spec = importlib.util.spec_from_file_location(
    "verify_test_coverage", Path(__file__).with_name("verify-test-coverage.py")
)
verify = importlib.util.module_from_spec(spec)
spec.loader.exec_module(verify)


def trx(*results: tuple[str, str, str], total: int | None = None) -> str:
    """A TRX of (id, name, outcome); line ends and tabs as character references."""
    rows = "".join(
        f"<UnitTestResult testId={quoteattr(test_id)} testName={quoteattr(name)} "
        f"outcome={quoteattr(outcome)} />"
        for test_id, name, outcome in results
    )
    count = len(results) if total is None else total
    return (
        '<?xml version="1.0" encoding="utf-8"?>'
        '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">'
        f'<Results>{rows}</Results><ResultSummary><Counters total="{count}" />'
        "</ResultSummary></TestRun>"
    )


def passed(test_id: str, name: str) -> tuple[str, str, str]:
    return test_id, name, "Passed"


class VerifyCoverageTests(unittest.TestCase):
    def run_verify(
        self,
        expected: dict[str, list[str]],
        files: dict[str, str],
        *,
        postgres_projects: set[str] | None = None,
        extra_npgsql: str = "",
    ) -> tuple[int, str]:
        pg_set = postgres_projects or set()
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            results = root / "trx"
            results.mkdir()
            for file_name, content in files.items():
                (results / file_name).write_text(content, encoding="utf-8")
            manifest = root / "expected.json"
            projects = {
                name: {
                    "reaches_postgres": name in pg_set,
                    "count": len(tests),
                    "tests": tests,
                }
                for name, tests in expected.items()
            }
            manifest.write_text(json.dumps({"projects": projects}), encoding="utf-8")
            argv = [
                "verify",
                "--expected",
                str(manifest),
                "--results-dir",
                str(results),
                "--default-npgsql",
                "9.0.3",
                "--extra-npgsql",
                extra_npgsql,
            ]
            errors = io.StringIO()
            with mock.patch("sys.argv", argv), contextlib.redirect_stderr(errors), \
                    contextlib.redirect_stdout(io.StringIO()):
                code = verify.main()
            return code, errors.getvalue()

    def assert_violation(self, result: tuple[int, str], *texts: str) -> None:
        self.assertEqual(1, result[0])
        for text in texts:
            self.assertIn(text, result[1])

    def test_both_ways_of_writing_a_name_match(self) -> None:
        listed = ["T(\u240a)", "T(\u2409)", "T(\u2028)", "T(\U0001F600)"]
        ran = ["T(\n)", "T(\t)", "T(\u2028)", "T(\\ud83d\\ude00)"]
        content = trx(*[passed(str(i), name) for i, name in enumerate(ran)])
        self.assertEqual(
            (0, ""), self.run_verify({"P": listed}, {"9.0.3__P__all.trx": content})
        )

    def test_missing_test(self) -> None:
        result = self.run_verify(
            {"P": ["A", "B(\u240a)"]}, {"9.0.3__P__all.trx": trx(passed("1", "A"))}
        )
        self.assert_violation(result, "MISSING TESTS", "B(\u240a)")

    def test_one_of_two_equal_names_is_missing(self) -> None:
        result = self.run_verify(
            {"P": ["A", "A"]}, {"9.0.3__P__all.trx": trx(passed("1", "A"))}
        )
        self.assert_violation(result, "MISSING TESTS", "missing 1")

    def test_one_too_many(self) -> None:
        content = trx(passed("1", "A"), passed("2", "A"))
        result = self.run_verify({"P": ["A"]}, {"9.0.3__P__all.trx": content})
        self.assert_violation(result, "UNEXPECTED TESTS")

    def test_duplicate_across_shards(self) -> None:
        result = self.run_verify(
            {"P": ["A"]},
            {
                "9.0.3__P__shard1.trx": trx(passed("1", "A")),
                "9.0.3__P__shard2.trx": trx(passed("1", "A")),
            },
        )
        self.assert_violation(result, "DUPLICATE TESTS")

    def test_count_that_differs(self) -> None:
        content = trx(passed("1", "A"), total=2)
        result = self.run_verify({"P": ["A"]}, {"9.0.3__P__all.trx": content})
        self.assert_violation(result, "TRX integrity error")

    def test_failed_test(self) -> None:
        content = trx(("1", "A", "Failed"))
        result = self.run_verify({"P": ["A"]}, {"9.0.3__P__all.trx": content})
        self.assert_violation(result, "NON-PASSING TESTS", "A (Failed)")

    def test_missing_project(self) -> None:
        result = self.run_verify(
            {"P": ["A"], "Q": ["B"]}, {"9.0.3__P__all.trx": trx(passed("1", "A"))}
        )
        self.assert_violation(result, "MISSING PROJECT: 'Q'")

    def test_missing_counters_element_is_integrity_error(self) -> None:
        no_counters = (
            '<?xml version="1.0" encoding="utf-8"?>'
            '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">'
            "<Results /></TestRun>"
        )
        result = self.run_verify({"P": []}, {"9.0.3__P__all.trx": no_counters})
        self.assert_violation(result, "TRX integrity error", "missing ResultSummary/Counters/@total")

    def test_extra_npgsql_requires_postgres_projects_and_rejects_non_postgres(self) -> None:
        ok = self.run_verify(
            {"Unit": ["U1"], "Pg": ["P1"]},
            {
                "9.0.3__Unit__all.trx": trx(passed("1", "U1")),
                "9.0.3__Pg__all.trx": trx(passed("2", "P1")),
                "10.0.4__Pg__all.trx": trx(passed("2", "P1")),
            },
            postgres_projects={"Pg"},
            extra_npgsql="10.0.4",
        )
        self.assertEqual((0, ""), ok)

        missing_extra = self.run_verify(
            {"Unit": ["U1"], "Pg": ["P1"]},
            {
                "9.0.3__Unit__all.trx": trx(passed("1", "U1")),
                "9.0.3__Pg__all.trx": trx(passed("2", "P1")),
            },
            postgres_projects={"Pg"},
            extra_npgsql="10.0.4",
        )
        self.assert_violation(missing_extra, "MISSING PROJECT: 'Pg'", "Npgsql 10.0.4")

        unexpected_non_pg = self.run_verify(
            {"Unit": ["U1"], "Pg": ["P1"]},
            {
                "9.0.3__Unit__all.trx": trx(passed("1", "U1")),
                "9.0.3__Pg__all.trx": trx(passed("2", "P1")),
                "10.0.4__Pg__all.trx": trx(passed("2", "P1")),
                "10.0.4__Unit__all.trx": trx(passed("1", "U1")),
            },
            postgres_projects={"Pg"},
            extra_npgsql="10.0.4",
        )
        self.assert_violation(unexpected_non_pg, "Unexpected TRX for non-PostgreSQL project 'Unit'")


if __name__ == "__main__":
    unittest.main()
