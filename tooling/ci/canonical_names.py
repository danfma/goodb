"""One form for a test name, however it was written.

`--list-tests` shows a control character as `U+2400 + code` (a line end is U+240A). A TRX keeps
the characters XML allows (tab, CR, LF, U+0085, U+2028) and writes the others, surrogate pairs
included, as `\\uxxxx`. The canonical form is that of the TRX, so it is only ever escaped, never
decoded: text that is already an escape in the source of a test stays what it is on both sides.
"""

from __future__ import annotations

# The pictures of the control characters U+0000-U+001F and U+007F-U+009F.
_CONTROL_PICTURES = {
    0x2400 + code: code for code in (*range(0x20), *range(0x7F, 0xA0))
}
_LINE_SEPARATORS = {0x2028: "\\u2028", 0x2029: "\\u2029"}


def _xml_allows(code: int) -> bool:
    return code in (0x09, 0x0A, 0x0D) or 0x20 <= code <= 0xD7FF or 0xE000 <= code <= 0xFFFD


def _escape(code: int) -> str:
    if code > 0xFFFF:
        offset = code - 0x10000
        return f"\\u{0xD800 + (offset >> 10):04x}\\u{0xDC00 + (offset & 0x3FF):04x}"
    return chr(code) if _xml_allows(code) else f"\\u{code:04x}"


def canonical_name(name: str) -> str:
    """The key to compare a name of `--list-tests` with one of a TRX."""
    return "".join(_escape(ord(char)) for char in name.translate(_CONTROL_PICTURES))


def readable_name(name: str) -> str:
    """A name on one line, for a message: controls as `--list-tests` shows them."""
    shown = (
        chr(0x2400 + ord(char)) if ord(char) < 0x20 or 0x7F <= ord(char) < 0xA0 else char
        for char in name
    )
    return "".join(shown).translate(_LINE_SEPARATORS)
