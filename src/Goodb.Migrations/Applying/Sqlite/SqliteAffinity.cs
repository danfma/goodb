namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>What SQLite makes of the declared type of a column, by the rules of its documentation.</summary>
internal enum SqliteAffinity
{
    Integer,
    Text,
    Blob,
    Real,
    Numeric,
}

/// <summary>Reads the affinity of a declared type, here and in a query.</summary>
internal static class SqliteAffinities
{
    // The first that has a part in the type gives it; an empty type is a blob, and any other one a number.
    private static readonly IReadOnlyList<(SqliteAffinity Affinity, string[] Parts)> Rules =
    [
        (SqliteAffinity.Integer, ["INT"]),
        (SqliteAffinity.Text, ["CHAR", "CLOB", "TEXT"]),
        (SqliteAffinity.Blob, ["BLOB"]),
        (SqliteAffinity.Real, ["REAL", "FLOA", "DOUB"]),
    ];

    public static SqliteAffinity Of(string declaredType)
    {
        var type = declaredType.ToUpperInvariant();

        return type.Length == 0
            ? SqliteAffinity.Blob
            : Rules
                .Where(x => x.Parts.Any(y => type.Contains(y, StringComparison.Ordinal)))
                .Select(x => x.Affinity)
                .FirstOrDefault(SqliteAffinity.Numeric);
    }

    /// <summary>The expression that gives the name of the affinity of the type that <paramref name="column"/> holds.</summary>
    public static string InSql(string column)
    {
        var rules = Rules.Select(x =>
            $"WHEN {string.Join(" OR ", x.Parts.Select(y => $"instr(upper({column}), '{y}') > 0"))} THEN '{x.Affinity}'"
        );

        return $"CASE WHEN {column} = '' THEN '{SqliteAffinity.Blob}' {string.Join(' ', rules)} ELSE '{SqliteAffinity.Numeric}' END";
    }
}
