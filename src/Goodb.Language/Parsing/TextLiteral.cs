using System.Text;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>Decodes the content of a text literal (016: quotes and line breaks reach the database unchanged).</summary>
internal static class TextLiteral
{
    /// <summary>
    /// A text of a schema or of a migration in quotes. <c>\"</c> is the one escape there, so a quote alone is escaped and a
    /// backslash stays as it is.
    /// </summary>
    public static string QuoteSchema(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";

    /// <summary>
    /// The value of a literal in a unit, with the C# escapes <c>\" \\ \n \r \t</c>. Returns
    /// <see langword="null"/> and the offending escape when there is another one.
    /// </summary>
    public static string? Decode(string raw, out string? unknownEscape)
    {
        unknownEscape = null;
        var value = new StringBuilder(raw.Length);

        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] != '\\')
            {
                value.Append(raw[i]);
                continue;
            }

            var escaped = i + 1 < raw.Length ? raw[i + 1] : '\0';

            var decoded = escaped switch
            {
                '"' => '"',
                '\\' => '\\',
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                _ => '\0',
            };

            if (decoded == '\0')
            {
                unknownEscape = "\\" + escaped;
                return null;
            }

            value.Append(decoded);
            i++;
        }

        return value.ToString();
    }

    /// <summary>
    /// The value of a literal in a schema. Only <c>\"</c> is an escape there, so that a <c>regex</c> or a
    /// <c>check</c> keeps its backslashes and the database definition does not change.
    /// </summary>
    public static string DecodeSchema(string raw) => raw.Replace("\\\"", "\"");
}
