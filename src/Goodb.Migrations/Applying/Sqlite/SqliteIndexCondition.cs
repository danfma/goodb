using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>
/// Compares the <c>WHERE</c> predicate of a SQLite <c>CREATE INDEX</c> statement with the declared condition using
/// <see cref="SqliteToken"/>, ignoring layout, comments, identifier quoting and keyword/identifier case.
/// </summary>
internal static class SqliteIndexCondition
{
    private const string UnreadReason = "its SQL could not be read.";

    public static IndexConditionComparison? Compare(string catalogSql, string declaredConditionSql)
    {
        var catalogTokens = SqliteToken.Of(catalogSql);
        var declaredTokens = SqliteToken.Of(declaredConditionSql);

        if (catalogTokens is null || declaredTokens is null)
        {
            return new IndexConditionComparison.NotCompared(UnreadReason);
        }

        var actual = Normalize([.. catalogTokens.SkipWhile(x => !x.Is("WHERE")).Skip(1)]);
        var declared = Normalize(declaredTokens);

        if (actual.Length == 0)
        {
            return new IndexConditionComparison.NotCompared(UnreadReason);
        }

        if (string.Equals(actual, declared, StringComparison.Ordinal))
        {
            return null;
        }

        var actualText = RawPredicateOf(catalogSql) ?? actual;

        return new IndexConditionComparison.Differs(actualText, declaredConditionSql);
    }

    private static string? RawPredicateOf(string catalogSql)
    {
        var at = 0;

        while (at < catalogSql.Length)
        {
            var piece = SqlPieces.At(catalogSql, at, DatabaseName.Sqlite);

            if (
                piece.Kind == SqlPieceKind.Word
                && catalogSql
                    .AsSpan(at, piece.End - at)
                    .Equals("WHERE", StringComparison.OrdinalIgnoreCase)
            )
            {
                var raw = catalogSql[piece.End..].Trim().TrimEnd(';').Trim();

                return raw.Length == 0 ? null : raw;
            }

            at = piece.End;
        }

        return null;
    }

    private static string Normalize(List<SqliteToken> raw)
    {
        var tokens = TrimTrailingSemicolons(raw);
        var unwrapped = UnwrapOuterParentheses(tokens);
        var canonical = CanonicalizeInequality(unwrapped);

        return string.Join(" ", canonical);
    }

    private static List<SqliteToken> TrimTrailingSemicolons(List<SqliteToken> tokens)
    {
        var end = tokens.Count;

        while (end > 0 && tokens[end - 1].Is(";"))
        {
            end--;
        }

        return tokens.GetRange(0, end);
    }

    private static List<SqliteToken> UnwrapOuterParentheses(List<SqliteToken> tokens)
    {
        var start = 0;
        var end = tokens.Count;

        while (
            end - start >= 2 && tokens[start].Is("(") && ClosingIndex(tokens, start, end) == end - 1
        )
        {
            start++;
            end--;
        }

        return tokens.GetRange(start, end - start);
    }

    private static int ClosingIndex(List<SqliteToken> tokens, int open, int end)
    {
        var depth = 0;

        for (var i = open; i < end; i++)
        {
            if (tokens[i].Is("("))
            {
                depth++;
            }
            else if (tokens[i].Is(")"))
            {
                depth--;

                if (depth == 0)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private static List<SqliteToken> CanonicalizeInequality(List<SqliteToken> tokens)
    {
        var result = new List<SqliteToken>(tokens.Count);

        for (var i = 0; i < tokens.Count; i++)
        {
            if (i + 1 < tokens.Count && tokens[i].Is("!") && tokens[i + 1].Is("="))
            {
                result.Add(new SqliteToken(SqliteTokenKind.Symbol, "<"));
                result.Add(new SqliteToken(SqliteTokenKind.Symbol, ">"));
                i++;
            }
            else
            {
                result.Add(tokens[i]);
            }
        }

        return result;
    }
}
