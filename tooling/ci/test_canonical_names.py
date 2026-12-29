import unittest

from canonical_names import canonical_name, readable_name


class CanonicalNameTests(unittest.TestCase):
    def assert_same(self, listed: str, trx: str) -> None:
        self.assertEqual(canonical_name(listed), canonical_name(trx))

    def test_line_ends(self) -> None:
        self.assert_same("T(a\u240ab\u240d\u240a)", "T(a\nb\r\n)")

    def test_tab(self) -> None:
        self.assert_same("T(\u2409)", "T(\t)")

    def test_next_line(self) -> None:
        self.assert_same("T(\u2485)", "T(\x85)")

    def test_line_and_paragraph_separators(self) -> None:
        self.assert_same("T(\u2028\u2029)", "T(\u2028\u2029)")

    def test_emoji_is_a_surrogate_pair_in_a_trx(self) -> None:
        self.assert_same("T(\U0001F600)", "T(\\ud83d\\ude00)")

    def test_control_that_xml_refuses(self) -> None:
        self.assert_same("T(\u2400b\u241b)", "T(\\u0000b\\u001b)")

    def test_an_escape_written_in_a_test_is_not_the_character(self) -> None:
        self.assertNotEqual(canonical_name("T(\\u0041)"), canonical_name("T(A)"))

    def test_different_names_stay_different(self) -> None:
        names = ["T(\n)", "T(\r)", "T(\t)", "T( )", "T(\u2028)", "T(\u2029)", "T()"]
        self.assertEqual(len(names), len({canonical_name(name) for name in names}))

    def test_readable_name_is_one_line(self) -> None:
        self.assertEqual(
            "T(a\u240a\u2409\\u2028\u00e9)", readable_name("T(a\n\t\u2028\u00e9)")
        )


if __name__ == "__main__":
    unittest.main()
