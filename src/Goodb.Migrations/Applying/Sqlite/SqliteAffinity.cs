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

/// <summary>Reads the affinity of a declared type.</summary>
internal static class SqliteAffinities
{
    public static SqliteAffinity Of(string declaredType)
    {
        var type = declaredType.ToUpperInvariant();

        return type switch
        {
            _ when type.Contains("INT", StringComparison.Ordinal) => SqliteAffinity.Integer,
            _ when Holds(type, "CHAR", "CLOB", "TEXT") => SqliteAffinity.Text,
            "" => SqliteAffinity.Blob,
            _ when type.Contains("BLOB", StringComparison.Ordinal) => SqliteAffinity.Blob,
            _ when Holds(type, "REAL", "FLOA", "DOUB") => SqliteAffinity.Real,
            _ => SqliteAffinity.Numeric,
        };
    }

    private static bool Holds(string type, params string[] parts) =>
        parts.Any(x => type.Contains(x, StringComparison.Ordinal));
}
