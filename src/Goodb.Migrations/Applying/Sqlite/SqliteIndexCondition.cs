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
        var catalogTokens = TokensOf(catalogSql);
        var declaredTokens = TokensOf(declaredConditionSql);

        if (catalogTokens is null || declaredTokens is null)
        {
            return new IndexConditionComparison.NotCompared(UnreadReason);
        }

        var actual = SqliteExpressionText.Normalize([
            .. catalogTokens.SkipWhile(x => !x.Is("WHERE")).Skip(1),
        ]);
        var declared = SqliteExpressionText.Normalize(declaredTokens);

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

    private static List<SqliteToken>? TokensOf(string sql) =>
        SqliteToken.Of(CoalesceText.Joined(sql, DatabaseName.Sqlite));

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
}
