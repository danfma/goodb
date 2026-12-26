namespace Goodb.Providers.ConformanceTests.Chains;

/// <summary>
/// The SQL that a person writes to give each row that lacks a value one of its own, within what the bounds of a random
/// schema take.
/// </summary>
internal static class ChainFill
{
    /// <summary>Gives a value to each row where the column holds <c>NULL</c>; with <paramref name="isUnique"/>, one that no other row holds.</summary>
    public static string Values(string table, string column, string type, bool isUnique)
    {
        var candidates = type switch
        {
            "boolean" => "SELECT g FROM unnest(ARRAY[true, false]) g",
            "uuid" => "SELECT md5('f' || g)::uuid FROM generate_series(1, 40) g",
            "text" => "SELECT 'f' || g FROM generate_series(1, 40) g",
            "character(1)" or "character varying(1)" =>
                "SELECT chr(96 + g) FROM generate_series(1, 26) g",
            _ => $"SELECT g::{type} FROM generate_series(1, 10) g",
        };

        return Assigned(table, column, candidates, isUnique);
    }

    /// <summary>Points each row where a reference holds <c>NULL</c> at a row of its target.</summary>
    public static string Reference(
        string table,
        string column,
        string target,
        string key,
        bool isUnique
    ) => Assigned(table, column, $"SELECT \"{key}\" FROM {target}", isUnique);

    private static string Assigned(string table, string column, string candidates, bool isUnique)
    {
        var free = isUnique
            ? $"WHERE v.value NOT IN (SELECT \"{column}\" FROM {table} WHERE \"{column}\" IS NOT NULL)"
            : "";

        // Without 'unique' the values go round; with it each is taken once.
        var match = isUnique ? "g.n = d.n" : "g.n = (d.n - 1) % g.total + 1";

        return $"""
            UPDATE {table} AS t SET "{column}" = v.value
            FROM (
                SELECT d.row_id, g.value
                FROM (SELECT ctid AS row_id, row_number() OVER (ORDER BY ctid) AS n FROM {table} WHERE "{column}" IS NULL) d
                JOIN (
                    SELECT v.value, row_number() OVER (ORDER BY v.value) AS n, count(*) OVER () AS total
                    FROM ({candidates}) v(value) {free}
                ) g ON {match}
            ) v
            WHERE t.ctid = v.row_id;
            """;
    }
}
