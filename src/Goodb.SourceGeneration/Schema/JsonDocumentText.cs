using System.Text.RegularExpressions;

namespace Goodb.SourceGeneration.Schema;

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

    // Arrays are all that nests, so their depth is counted instead of recursed over: a stack overflow takes the
    // compiler down.
    public static bool IsValid(string text)
    {
        var position = 0;
        var depth = 0;

        while (true)
        {
            if (Peek(text, ref position) == '[')
            {
                position++;
                depth++;

                if (Peek(text, ref position) != ']')
                {
                    continue;
                }
            }
            else
            {
                var scalar = Scalar.Match(text, position);

                if (!scalar.Success)
                {
                    return false;
                }

                position += scalar.Length;
            }

            if (!CloseArrays(text, ref position, ref depth))
            {
                return false;
            }

            if (depth == 0)
            {
                SkipWhiteSpace(text, ref position);

                return position == text.Length;
            }
        }
    }

    // What may follow a value inside arrays: the ']' of each that ends, then the ',' before the next value.
    private static bool CloseArrays(string text, ref int position, ref int depth)
    {
        while (depth > 0)
        {
            var separator = Peek(text, ref position);
            position++;

            if (separator == ',')
            {
                return true;
            }

            if (separator != ']')
            {
                return false;
            }

            depth--;
        }

        return true;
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
