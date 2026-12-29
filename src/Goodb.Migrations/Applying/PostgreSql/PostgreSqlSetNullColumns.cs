using System.Text;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>
/// Reads the column list of a PostgreSQL 15+ <c>ON DELETE SET NULL (col, …)</c> clause from the text returned by
/// <c>pg_get_constraintdef(oid)</c> (084).
/// </summary>
internal static class PostgreSqlSetNullColumns
{
    private const string Marker = " ON DELETE SET NULL";

    public static List<string> Parse(string constraintDef)
    {
        var at = constraintDef.IndexOf(Marker, StringComparison.OrdinalIgnoreCase);

        if (at < 0)
        {
            return [];
        }

        var pos = SkipWhitespace(constraintDef, at + Marker.Length);

        if (pos >= constraintDef.Length || constraintDef[pos] != '(')
        {
            return [];
        }

        pos++;
        var columns = new List<string>();

        while (pos < constraintDef.Length)
        {
            pos = SkipWhitespace(constraintDef, pos);

            if (pos >= constraintDef.Length || constraintDef[pos] == ')')
            {
                break;
            }

            columns.Add(ReadIdentifier(constraintDef, ref pos));
            pos = SkipWhitespace(constraintDef, pos);

            if (pos < constraintDef.Length && constraintDef[pos] == ',')
            {
                pos++;
            }
        }

        return columns;
    }

    private static int SkipWhitespace(string text, int pos)
    {
        while (pos < text.Length && char.IsWhiteSpace(text[pos]))
        {
            pos++;
        }

        return pos;
    }

    private static string ReadIdentifier(string text, ref int pos)
    {
        if (text[pos] == '"')
        {
            return ReadQuotedIdentifier(text, ref pos);
        }

        var start = pos;

        while (
            pos < text.Length
            && text[pos] != ','
            && text[pos] != ')'
            && !char.IsWhiteSpace(text[pos])
        )
        {
            pos++;
        }

        return text[start..pos];
    }

    private static string ReadQuotedIdentifier(string text, ref int pos)
    {
        pos++;
        var name = new StringBuilder();

        while (pos < text.Length)
        {
            if (text[pos] != '"')
            {
                name.Append(text[pos++]);

                continue;
            }

            if (pos + 1 < text.Length && text[pos + 1] == '"')
            {
                name.Append('"');
                pos += 2;
            }
            else
            {
                pos++;
                break;
            }
        }

        return name.ToString();
    }
}
