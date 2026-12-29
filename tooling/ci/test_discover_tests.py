import importlib.util
import unittest
from pathlib import Path

spec = importlib.util.spec_from_file_location(
    "discover_tests", Path(__file__).with_name("discover-tests.py")
)
discover_tests = importlib.util.module_from_spec(spec)
spec.loader.exec_module(discover_tests)


def listing(*names: str, count: int | None = None, end: str = "\n") -> str:
    found = len(names) if count is None else count
    lines = ["Listing:", *[f"  {name}" for name in names]]
    lines.append(f"Test discovery summary: found {found} test(s)")
    return end.join(lines) + end


class ParseListTestsTests(unittest.TestCase):
    def test_separators_inside_a_name_do_not_cut_it(self) -> None:
        names = [f"T(a{char}b)" for char in "\u2028\u2029\x85\x0b\x0c\x1c\x1d\x1e"]
        self.assertEqual(
            sorted(names), discover_tests.parse_list_tests("P", listing(*names))
        )

    def test_crlf_output(self) -> None:
        self.assertEqual(
            ["A", "B"], discover_tests.parse_list_tests("P", listing("B", "A", end="\r\n"))
        )

    def test_count_that_differs_is_an_error(self) -> None:
        with self.assertRaises(RuntimeError):
            discover_tests.parse_list_tests("P", listing("A", count=2))


if __name__ == "__main__":
    unittest.main()
