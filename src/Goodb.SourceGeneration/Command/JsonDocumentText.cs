using System.Text.RegularExpressions;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Whether a GoodbQL string literal is a JSON document. A literal cannot hold a double quote, so no document it
/// writes has a string or a member name: what is left are numbers, words, arrays and the empty object.
/// </summary>
internal static class JsonDocumentText
{
    private static readonly Regex Scalar = new(
        @"\G(-?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][+-]?[0-9]+)?|true|false|null|\{[ \t\r\n]*\})",
        RegexOptions.CultureInvariant
    );

    public static bool IsValid(string text)
    {
        var position = 0;

        if (!ReadValue(text, ref position))
        {
            return false;
        }

        SkipWhiteSpace(text, ref position);

        return position == text.Length;
    }

    private static bool ReadValue(string text, ref int position)
    {
        if (Peek(text, ref position) == '[')
        {
            position++;

            return ReadItems(text, ref position);
        }

        var scalar = Scalar.Match(text, position);
        position += scalar.Length;

        return scalar.Success;
    }

    // What follows '[', up to and including its ']'.
    private static bool ReadItems(string text, ref int position)
    {
        if (Peek(text, ref position) == ']')
        {
            position++;

            return true;
        }

        while (ReadValue(text, ref position))
        {
            var separator = Peek(text, ref position);
            position++;

            if (separator != ',')
            {
                return separator == ']';
            }
        }

        return false;
    }

    // The next character that is not white space, or '\0' at the end.
    private static char Peek(string text, ref int position)
    {
        SkipWhiteSpace(text, ref position);

        return position < text.Length ? text[position] : '\0';
    }

    private static void SkipWhiteSpace(string text, ref int position)
    {
        while (position < text.Length && text[position] is ' ' or '\t' or '\r' or '\n')
        {
            position++;
        }
    }
}
