import contextlib
import importlib.util
import io
import tempfile
import unittest
from pathlib import Path

spec = importlib.util.spec_from_file_location(
    "check_agent_notes", Path(__file__).with_name("check-agent-notes.py")
)
notes = importlib.util.module_from_spec(spec)
spec.loader.exec_module(notes)


class CheckAgentNotesTests(unittest.TestCase):
    def setUp(self) -> None:
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)

        self.write("AGENTS.md", "# Notes\n")
        self.write("CLAUDE.md", "@AGENTS.md\n")
        self.write("GEMINI.md", "@AGENTS.md\n")
        self.write("src/App/Thing.cs", "")
        self.write("contributing/parsers.md", "# Parsers\n")

    def write(self, path: str, text: str) -> None:
        file = self.root / path
        file.parent.mkdir(parents=True, exist_ok=True)
        file.write_text(text, encoding="utf-8")

    def problems(self) -> list[str]:
        return notes.problems_of(self.root)

    def test_takes_notes_that_hold(self) -> None:
        self.write(
            "AGENTS.md",
            "Read [the parsers](contributing/parsers.md#rules), `src/App/` and `src/App/Thing.cs`.\n"
            "```sh\nbash src/App/Thing.cs --filter \"/*/*/Some/*\"\n```\n"
            "See <https://example.com/a/b> and [a site](https://example.com/c).\n",
        )

        self.assertEqual(self.problems(), [])

    def test_refuses_too_many_lines(self) -> None:
        self.write("AGENTS.md", "x\n" * notes.MOST_LINES)
        self.assertEqual(self.problems(), [])

        self.write("AGENTS.md", "x\n" * (notes.MOST_LINES + 1))
        self.assertEqual(self.problems(), ["AGENTS.md: 121 lines, and 120 are the most"])

    def test_counts_bytes_and_not_characters(self) -> None:
        self.write("AGENTS.md", "é" * (notes.MOST_BYTES // 2))
        self.assertEqual(self.problems(), [])

        self.write("AGENTS.md", "é" * (notes.MOST_BYTES // 2) + "x")
        self.assertEqual(self.problems(), ["AGENTS.md: 10241 bytes, and 10240 are the most"])

    def test_refuses_an_agent_file_without_the_import(self) -> None:
        self.write("CLAUDE.md", "Read `AGENTS.md`, or @AGENTS.md.\n")
        (self.root / "GEMINI.md").unlink()

        self.assertEqual(
            self.problems(),
            [
                "CLAUDE.md: no line that is '@AGENTS.md'",
                "GEMINI.md: no line that is '@AGENTS.md'",
            ],
        )

    def test_refuses_a_repository_without_the_notes(self) -> None:
        (self.root / "AGENTS.md").unlink()

        self.assertEqual(self.problems(), ["AGENTS.md: does not exist"])

    def test_names_each_path_that_does_not_exist_with_its_line(self) -> None:
        self.write("AGENTS.md", "Fine.\nSee [a page](contributing/gone.md) and `src/Gone/`.\n")
        self.write("contributing/parsers.md", "```sh\nbash tooling/gone.sh\n```\n`Gone.props`\n")

        self.assertEqual(
            self.problems(),
            [
                "AGENTS.md:2: 'contributing/gone.md' does not exist",
                "AGENTS.md:2: 'src/Gone/' does not exist",
                "contributing/parsers.md:2: 'tooling/gone.sh' does not exist",
                "contributing/parsers.md:4: 'Gone.props' does not exist",
            ],
        )

    def test_a_link_starts_at_its_page_and_a_path_in_code_at_the_root(self) -> None:
        self.write(
            "contributing/parsers.md", "[notes](../AGENTS.md) `src/App/Thing.cs` [no](src/App)\n"
        )

        self.assertEqual(
            self.problems(), ["contributing/parsers.md:1: 'src/App' does not exist"]
        )

    def test_a_link_inside_code_is_no_link_and_one_around_code_is(self) -> None:
        self.write("AGENTS.md", "`[a](gone.md)` [`b`](gone-too.md)\n")

        self.assertEqual(self.problems(), ["AGENTS.md:1: 'gone-too.md' does not exist"])

    def test_a_link_has_no_placeholder(self) -> None:
        self.write("AGENTS.md", "[a](<name>.md)\n")

        self.assertEqual(self.problems(), ["AGENTS.md:1: '<name>.md' does not exist"])

    def test_checks_what_stands_before_a_placeholder(self) -> None:
        self.write("AGENTS.md", "`src/<project>/x.cs` `src/App/*.cs` `gone/<project>/x.cs`\n")

        self.assertEqual(self.problems(), ["AGENTS.md:1: 'gone/<project>/x.cs' does not exist"])

    def test_does_not_take_other_code_for_a_path(self) -> None:
        self.write("AGENTS.md", "`postgres::index`, `a.b`, `/*/*/Tests/*`, `!`, `.goql`, `x / y`\n")

        self.assertEqual(self.problems(), [])

    def test_the_exit_code_says_whether_the_notes_hold(self) -> None:
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(notes.main(["--root", str(self.root)]), 0)

        self.write("CLAUDE.md", "")
        errors = io.StringIO()

        with contextlib.redirect_stderr(errors):
            self.assertEqual(notes.main(["--root", str(self.root)]), 1)

        self.assertIn("::error::CLAUDE.md", errors.getvalue())


if __name__ == "__main__":
    unittest.main()
