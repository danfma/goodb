import contextlib
import importlib.util
import io
import json
import re
import unittest
import urllib.error
from http.client import IncompleteRead
from pathlib import Path
from unittest import mock

spec = importlib.util.spec_from_file_location(
    "cleanup_test_artifacts", Path(__file__).with_name("cleanup-test-artifacts.py")
)
cleanup = importlib.util.module_from_spec(spec)
spec.loader.exec_module(cleanup)

REPO_ROOT = Path(__file__).resolve().parents[2]
CI_WORKFLOW = REPO_ROOT / ".github" / "workflows" / "ci.yml"


def make_response(payload: object = None) -> mock.MagicMock:
    body = b"" if payload is None else json.dumps(payload).encode("utf-8")
    resp = mock.MagicMock()
    resp.read.return_value = body
    resp.__enter__.return_value = resp
    resp.__exit__.return_value = False
    return resp


class CleanupTestArtifactsTests(unittest.TestCase):
    def run_main(
        self,
        *,
        argv: list[str] | None = None,
        env: dict[str, str] | None = None,
        side_effect: object = None,
    ) -> tuple[int, str, str, list[tuple[str, str]]]:
        requests: list[tuple[str, str]] = []

        def fake_urlopen(req: object, timeout: int = 30) -> object:
            requests.append((req.get_method(), req.full_url))
            if callable(side_effect):
                return side_effect(req)
            if isinstance(side_effect, list):
                nxt = side_effect.pop(0)
                if isinstance(nxt, BaseException):
                    raise nxt
                return nxt
            if isinstance(side_effect, BaseException):
                raise side_effect
            return make_response()

        stdout = io.StringIO()
        stderr = io.StringIO()
        with (
            mock.patch(
                "sys.argv",
                argv or ["cleanup", "--repo", "danfma/goodb", "--run-id", "42"],
            ),
            mock.patch.dict("os.environ", {"GH_TOKEN": "tok"} if env is None else env, clear=True),
            mock.patch("urllib.request.urlopen", side_effect=fake_urlopen),
            contextlib.redirect_stdout(stdout),
            contextlib.redirect_stderr(stderr),
        ):
            code = cleanup.main()
        return code, stdout.getvalue(), stderr.getvalue(), requests

    def test_is_test_artifact_matches_only_test_artifacts(self) -> None:
        for name in (
            "expected-tests",
            "test-trx-build",
            "test-trx-unit",
            "test-trx-language",
            "test-trx-mig-10.0.4",
            "test-trx-conf-9.0.3-s1",
            "test-reports-build",
            "test-reports-conf-11.0.0-s2",
        ):
            with self.subTest(expected_true=name):
                self.assertTrue(cleanup.is_test_artifact(name))

        for name in ("docs-site", "github-pages", "packages", "other"):
            with self.subTest(expected_false=name):
                self.assertFalse(cleanup.is_test_artifact(name))

    def test_deletes_only_non_expired_test_artifacts_and_keeps_docs_site(self) -> None:
        listing = {
            "total_count": 5,
            "artifacts": [
                {"id": 10, "name": "expected-tests", "expired": False},
                {"id": 11, "name": "test-trx-build", "expired": False},
                {"id": 12, "name": "test-reports-unit", "expired": False},
                {"id": 13, "name": "docs-site", "expired": False},
                {"id": 14, "name": "test-trx-language", "expired": True},
            ],
        }
        code, stdout, stderr, requests = self.run_main(
            side_effect=[
                make_response(listing),
                make_response(),
                make_response(),
                make_response(),
            ]
        )
        self.assertEqual(0, code)
        self.assertEqual("", stderr)
        self.assertIn("Deleted 3 test artifact(s) from run #42 (kept 2 non-test artifact(s)).", stdout)
        self.assertEqual(
            [
                ("GET", "https://api.github.com/repos/danfma/goodb/actions/runs/42/artifacts?per_page=100&page=1"),
                ("DELETE", "https://api.github.com/repos/danfma/goodb/actions/artifacts/10"),
                ("DELETE", "https://api.github.com/repos/danfma/goodb/actions/artifacts/11"),
                ("DELETE", "https://api.github.com/repos/danfma/goodb/actions/artifacts/12"),
            ],
            requests,
        )

    def test_paginates_across_multiple_artifact_pages(self) -> None:
        page1 = {
            "total_count": 101,
            "artifacts": [
                {"id": i, "name": "docs-site", "expired": False} for i in range(1, 101)
            ],
        }
        page2 = {
            "total_count": 101,
            "artifacts": [
                {"id": 101, "name": "test-trx-unit", "expired": False},
            ],
        }
        code, stdout, _, requests = self.run_main(
            side_effect=[make_response(page1), make_response(page2), make_response()]
        )
        self.assertEqual(0, code)
        self.assertIn("Deleted 1 test artifact(s)", stdout)
        self.assertEqual(
            [
                ("GET", "https://api.github.com/repos/danfma/goodb/actions/runs/42/artifacts?per_page=100&page=1"),
                ("GET", "https://api.github.com/repos/danfma/goodb/actions/runs/42/artifacts?per_page=100&page=2"),
                ("DELETE", "https://api.github.com/repos/danfma/goodb/actions/artifacts/101"),
            ],
            requests,
        )

    def test_404_on_delete_is_ignored_and_continues(self) -> None:
        listing = {
            "total_count": 2,
            "artifacts": [
                {"id": 10, "name": "expected-tests", "expired": False},
                {"id": 11, "name": "test-trx-build", "expired": False},
            ],
        }
        code, stdout, _, _ = self.run_main(
            side_effect=[
                make_response(listing),
                urllib.error.HTTPError("u", 404, "Not Found", None, io.BytesIO(b"")),
                make_response(),
            ]
        )
        self.assertEqual(0, code)
        self.assertIn("Deleted 1 test artifact(s)", stdout)
        self.assertNotIn("::warning::", stdout)

    def test_403_and_transient_errors_warn_and_exit_zero(self) -> None:
        errors = [
            urllib.error.HTTPError("u", 403, "Forbidden", None, io.BytesIO(b"")),
            urllib.error.HTTPError("u", 502, "Bad Gateway", None, io.BytesIO(b"")),
            urllib.error.URLError("unreachable"),
            TimeoutError("timed out"),
            IncompleteRead(b""),
        ]
        for error in errors:
            with self.subTest(error=type(error).__name__):
                code, stdout, _, _ = self.run_main(side_effect=error)
                self.assertEqual(0, code)
                self.assertIn("::warning::", stdout)

    def test_missing_token_warns_and_exits_zero(self) -> None:
        code, stdout, _, requests = self.run_main(env={})
        self.assertEqual(0, code)
        self.assertIn("::warning::", stdout)
        self.assertEqual([], requests)

    def test_invalid_arguments_return_non_zero(self) -> None:
        for argv in (
            ["cleanup", "--repo", "invalid", "--run-id", "42"],
            ["cleanup", "--repo", "danfma/goodb", "--run-id", "0"],
        ):
            with self.subTest(argv=argv):
                code, _, stderr, _ = self.run_main(argv=argv)
                self.assertEqual(1, code)
                self.assertIn("ERROR:", stderr)


class CiWorkflowArtifactPolicyTests(unittest.TestCase):
    def parse_upload_steps(self) -> list[dict[str, str]]:
        lines = CI_WORKFLOW.read_text(encoding="utf-8").splitlines()
        uploads: list[dict[str, str]] = []
        i = 0
        while i < len(lines):
            if re.match(r"^\s*-\s+name:\s*", lines[i]):
                block_indent = len(lines[i]) - len(lines[i].lstrip())
                j = i + 1
                while j < len(lines):
                    stripped = lines[j].strip()
                    indent = len(lines[j]) - len(lines[j].lstrip())
                    if stripped and not stripped.startswith("#") and indent <= block_indent:
                        break
                    j += 1
                block = "\n".join(lines[i:j])
                if "actions/upload-artifact@" in block:
                    entry: dict[str, str] = {}
                    for field in ("if", "name", "retention-days"):
                        match = re.search(rf"^\s+{field}:\s*(.+)$", block, re.MULTILINE)
                        if match:
                            entry[field] = match.group(1).strip()
                    # Capture artifact `name:` inside `with:`, not step `- name:`.
                    with_match = re.search(r"^\s+with:\s*\n((?:.|\n)+)$", block, re.MULTILINE)
                    if with_match:
                        name_match = re.search(r"^\s+name:\s*(.+)$", with_match.group(1), re.MULTILINE)
                        if name_match:
                            entry["artifact-name"] = name_match.group(1).strip()
                    uploads.append(entry)
                i = j
            else:
                i += 1
        return uploads

    def test_every_upload_sets_explicit_retention_and_matches_policy(self) -> None:
        uploads = self.parse_upload_steps()
        self.assertGreaterEqual(len(uploads), 12)

        docs_uploads = []
        for upload in uploads:
            artifact_name = upload.get("artifact-name", "")
            retention = upload.get("retention-days")
            with self.subTest(artifact=artifact_name):
                self.assertIsNotNone(retention, f"{artifact_name} is missing retention-days")
                retention_days = int(retention)
                self.assertLessEqual(retention_days, 7)

                if artifact_name == "docs-site":
                    docs_uploads.append(upload)
                    self.assertEqual(7, retention_days)
                    self.assertFalse(cleanup.is_test_artifact(artifact_name))
                elif artifact_name.startswith("test-reports-"):
                    self.assertEqual("failure()", upload.get("if"))
                    self.assertEqual(7, retention_days)
                    self.assertTrue(cleanup.is_test_artifact(artifact_name))
                else:
                    self.assertTrue(
                        cleanup.is_test_artifact(artifact_name),
                        f"Upload '{artifact_name}' is not covered by cleanup-test-artifacts.py",
                    )

        self.assertEqual(1, len(docs_uploads))

    def test_ci_job_runs_cleanup_only_on_green_non_skipped_run(self) -> None:
        text = CI_WORKFLOW.read_text(encoding="utf-8")
        self.assertEqual(1, len(re.findall(r"^\s+actions:\s*write\b", text, re.MULTILINE)))
        self.assertIn("if: success() && steps.gate.outputs.skipped != 'true'", text)
        self.assertIn("python3 tooling/ci/cleanup-test-artifacts.py", text)


if __name__ == "__main__":
    unittest.main()
