namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>
/// Compares the <c>WHERE</c> predicate of a SQLite <c>CREATE INDEX</c> statement with the declared condition using
/// <see cref="SqliteToken"/>, ignoring layout, comments, identifier quoting and keyword/identifier case.
/// </summary>
internal static class SqliteIndexCondition
{
    public static string? Warning(
        string catalogSql,
        string declaredConditionSql,
        string quotedTable,
        string quotedIndex
    )
    {
        var catalogTokens = SqliteToken.Of(catalogSql);
        var declaredTokens = SqliteToken.Of(declaredConditionSql);

        if (catalogTokens is null || declaredTokens is null)
        {
            return $"The condition of index {quotedIndex} on {quotedTable} was not compared.";
        }

        var actual = Normalize([.. catalogTokens.SkipWhile(x => !x.Is("WHERE")).Skip(1)]);
        var declared = Normalize(declaredTokens);

        if (actual.Length == 0)
        {
            return $"The condition of index {quotedIndex} on {quotedTable} was not compared.";
        }

        return string.Equals(actual, declared, StringComparison.Ordinal)
            ? null
            : $"The condition of index {quotedIndex} on {quotedTable} differs from the migrations: "
                + $"database has {actual}, migrations declare {declared}.";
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
