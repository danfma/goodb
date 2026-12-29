import contextlib
import importlib.util
import io
import json
import tempfile
import unittest
import urllib.error
from http.client import IncompleteRead
from pathlib import Path
from unittest import mock

spec = importlib.util.spec_from_file_location(
    "check_already_green", Path(__file__).with_name("check-already-green.py")
)
check = importlib.util.module_from_spec(spec)
spec.loader.exec_module(check)


class CheckAlreadyGreenTests(unittest.TestCase):
    def run_check(self, **urlopen: object) -> tuple[int, str, str]:
        with tempfile.TemporaryDirectory() as folder:
            output = Path(folder) / "output"
            argv = ["check", "--repo", "o/r", "--sha", "abc", "--current-run-id", "1",
                    "--github-output", str(output), "--summary-file", ""]
            log = io.StringIO()
            with mock.patch("sys.argv", argv), \
                    mock.patch.dict("os.environ", {"GH_TOKEN": "t"}), \
                    mock.patch("urllib.request.urlopen", **urlopen), \
                    contextlib.redirect_stdout(log):
                code = check.main()
            return code, output.read_text(encoding="utf-8"), log.getvalue()

    def test_an_api_error_runs_the_full_ci(self) -> None:
        errors = [
            urllib.error.HTTPError("u", 502, "Bad Gateway", None, None),
            urllib.error.URLError("unreachable"),
            TimeoutError("timed out"),
            IncompleteRead(b""),
        ]
        for error in errors:
            with self.subTest(error=type(error).__name__):
                code, output, log = self.run_check(side_effect=error)
                self.assertEqual(0, code)
                self.assertIn("skip=false", output)
                self.assertIn("::warning::", log)

    def test_an_answer_that_is_not_the_expected_json_runs_the_full_ci(self) -> None:
        for body in (b"<html>", b"[]", b'{"workflow_runs": null}'):
            with self.subTest(body=body):
                code, output, log = self.run_check(
                    side_effect=lambda *_, **__: io.BytesIO(body)
                )
                self.assertEqual(0, code)
                self.assertIn("skip=false", output)
                self.assertIn("::warning::", log)

    def answer(self, build: str) -> tuple[int, str, str]:
        run = {"id": 2, "head_sha": "abc", "status": "completed", "conclusion": "success",
               "event": "push", "head_branch": "main", "html_url": "url"}
        jobs = [{"name": "build", "conclusion": build}, {"name": "ci", "conclusion": "success"}]
        bodies = [{"workflow_runs": [run]}, {"jobs": jobs}]
        return self.run_check(
            side_effect=[io.BytesIO(json.dumps(body).encode()) for body in bodies]
        )

    def test_a_run_that_did_the_full_ci_skips(self) -> None:
        code, output, _ = self.answer(build="success")
        self.assertEqual(0, code)
        self.assertIn("skip=true\nverified_run_id=2\nverified_run_url=url\n", output)

    def test_a_run_that_skipped_the_build_does_not_skip(self) -> None:
        code, output, log = self.answer(build="skipped")
        self.assertEqual(0, code)
        self.assertIn("skip=false", output)
        self.assertNotIn("::warning::", log)

    def test_is_eligible_run_accepts_pull_request_targeting_main(self) -> None:
        pr_run = {
            "id": 2,
            "head_sha": "abc",
            "status": "completed",
            "conclusion": "success",
            "event": "pull_request",
            "head_repository": {"full_name": "o/r"},
            "pull_requests": [{"base": {"ref": "main"}}],
        }
        self.assertTrue(check.is_eligible_run(pr_run, "o/r", "abc", 1))
        self.assertTrue(
            check.is_eligible_run({**pr_run, "pull_requests": []}, "o/r", "abc", 1)
        )

    def test_is_eligible_run_refuses_invalid_candidates(self) -> None:
        base_pr = {
            "id": 2,
            "head_sha": "abc",
            "status": "completed",
            "conclusion": "success",
            "event": "pull_request",
            "head_repository": {"full_name": "o/r"},
            "pull_requests": [{"base": {"ref": "main"}}],
        }
        cases = {
            "another commit": {**base_pr, "head_sha": "def"},
            "the present run": {**base_pr, "id": 1},
            "not completed": {**base_pr, "status": "in_progress"},
            "not green": {**base_pr, "conclusion": "failure"},
            "fork repository": {**base_pr, "head_repository": {"full_name": "fork/r"}},
            "missing head_repository": {**base_pr, "head_repository": None},
            "another base branch": {**base_pr, "pull_requests": [{"base": {"ref": "dev"}}]},
            "push to another branch": {**base_pr, "event": "push", "head_branch": "dev"},
            "other event": {**base_pr, "event": "workflow_dispatch"},
        }
        for label, run in cases.items():
            with self.subTest(case=label):
                self.assertFalse(check.is_eligible_run(run, "o/r", "abc", 1))


if __name__ == "__main__":
    unittest.main()
