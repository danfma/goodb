using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Whether the value of a GoodbQL string literal is a JSON document that the column of its type takes. A
/// <c>Json</c> is a <c>jsonb</c> on PostgreSQL, which reads the escapes of a string, holds neither U+0000 nor half
/// of a surrogate pair and limits its numbers (<see cref="JsonbNumber"/>); a <c>JsonText</c> keeps any document as it
/// is written.
/// </summary>
internal static class JsonDocumentText
{
    private static readonly Regex Scalar = new(
        @"\G(-?(?<integer>0|[1-9][0-9]*)(\.(?<fraction>[0-9]+))?([eE](?<exponent>[+-]?[0-9]+))?|true|false|null)",
        RegexOptions.CultureInvariant
    );

    private static readonly Regex AnyString = new(
        @"\G""(?>[^""\\\x00-\x1F]+|\\[""\\/bfnrt]|\\u[0-9a-fA-F]{4})*""",
        RegexOptions.CultureInvariant
    );

    // A surrogate is only taken with its other half, as a character or as an escape, and U+0000 not at all.
    private static readonly Regex BinaryString = new(
        @"\G""(?>[^""\\\x00-\x1F\uD800-\uDFFF]+|[\uD800-\uDBFF][\uDC00-\uDFFF]|\\[""\\/bfnrt]"
            + @"|\\u(?!0000|[dD][89a-fA-F])[0-9a-fA-F]{4}"
            + @"|\\u[dD][89abAB][0-9a-fA-F]{2}\\u[dD][c-fC-F][0-9a-fA-F]{2})*""",
        RegexOptions.CultureInvariant
    );

    /// <summary>What an author is told about writing one of <paramref name="dslType"/>, in a diagnostic.</summary>
    public static string HowToWrite(string dslType) =>
        "write a JSON document in quotes, with \\\" before each quote of it, such as \"{\\\"name\\\": \\\"Ada\\\"}\""
        + (
            dslType == "Json"
                ? " (a Json takes no \\u0000, no half of a surrogate pair and "
                    + JsonbNumber.Limits
                    + ")"
                : ""
        );

    // What is open is kept in a stack of its own instead of recursed over: a stack overflow takes the compiler down.
    public static bool IsValid(string text, string dslType)
    {
        var isBinary = dslType == "Json";
        var strings = isBinary ? BinaryString : AnyString;
        var closers = new Stack<char>();
        var position = 0;

        while (true)
        {
            var next = Peek(text, ref position);

            if (next is '[' or '{')
            {
                var closer = next == '[' ? ']' : '}';
                position++;

                if (Peek(text, ref position) != closer)
                {
                    closers.Push(closer);

                    if (closer == '}' && !ReadsName(text, ref position, strings))
                    {
                        return false;
                    }

                    continue;
                }

                position++;
            }
            else if (
                next == '"'
                    ? !Reads(strings, text, ref position)
                    : !ReadsScalar(text, ref position, isBinary)
            )
            {
                return false;
            }

            if (!ReadsToNextValue(text, ref position, closers, strings))
            {
                return false;
            }

            if (closers.Count == 0)
            {
                SkipWhiteSpace(text, ref position);

                return position == text.Length;
            }
        }
    }

    // What may follow a value: the closer of each array or object that ends, then the ',' and, in an object, the name
    // before the next value.
    private static bool ReadsToNextValue(
        string text,
        ref int position,
        Stack<char> closers,
        Regex strings
    )
    {
        while (closers.Count > 0)
        {
            var separator = Peek(text, ref position);
            position++;

            if (separator == ',')
            {
                return closers.Peek() != '}' || ReadsName(text, ref position, strings);
            }

            if (separator != closers.Pop())
            {
                return false;
            }
        }

        return true;
    }

    // The name of a member of an object, with its ':'.
    private static bool ReadsName(string text, ref int position, Regex strings)
    {
        SkipWhiteSpace(text, ref position);

        if (!Reads(strings, text, ref position) || Peek(text, ref position) != ':')
        {
            return false;
        }

        position++;

        return true;
    }

    // A number, 'true', 'false' or 'null'.
    private static bool ReadsScalar(string text, ref int position, bool isBinary)
    {
        var match = Scalar.Match(text, position);
        position += match.Length;

        var integer = match.Groups["integer"];

        return match.Success
            && (
                !isBinary
                || !integer.Success
                || JsonbNumber.IsHeld(
                    integer.Value,
                    match.Groups["fraction"].Value,
                    match.Groups["exponent"].Value
                )
            );
    }

    private static bool Reads(Regex token, string text, ref int position)
    {
        var match = token.Match(text, position);
        position += match.Length;

        return match.Success;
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
