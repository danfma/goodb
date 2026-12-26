namespace Goodb.Providers.ConformanceTests.Chains;

/// <summary>
/// The SQL that a person writes to give each row that lacks a value one of its own, within what the bounds of a random
/// schema take.
/// </summary>
internal static class ChainFill
{
    /// <summary>Gives a value to each row where the column holds <c>NULL</c>; with <paramref name="isUnique"/>, one that no other row holds.</summary>
    public static string Values(string table, string column, string type, bool isUnique) =>
        Assigned(table, column, CandidatesOf(type), isUnique);

    /// <summary>The rows, as a query of one column, that a column of a type may hold.</summary>
    public static string CandidatesOf(string type) =>
        type switch
        {
            _ when type.EndsWith("[]", StringComparison.Ordinal) =>
                $"SELECT ARRAY[e.value] FROM ({CandidatesOf(type[..^2])}) e(value)",
            "jsonb" => "SELECT to_jsonb(g) FROM generate_series(1, 40) g",
            "timestamp with time zone" or "timestamptz" =>
                "SELECT timestamptz '2000-01-01' + g * interval '1 day' FROM generate_series(1, 40) g",
            "boolean" => "SELECT g FROM unnest(ARRAY[true, false]) g",
            "uuid" => "SELECT md5('f' || g)::uuid FROM generate_series(1, 40) g",
            "text" => "SELECT 'f' || g FROM generate_series(1, 40) g",
            "character(1)" or "character varying(1)" =>
                "SELECT chr(96 + g) FROM generate_series(1, 26) g",
            _ => $"SELECT g::{type} FROM generate_series(1, 10) g",
        };

    /// <summary>The keys of the rows that a reference may point at.</summary>
    public static string CandidatesOf(string target, string key) =>
        $"SELECT \"{key}\" FROM {target}";

    /// <summary>
    /// Gives each row a combination of values that no other row holds; the SQL fails with
    /// <paramref name="noneLeft"/> when there are more rows than combinations.
    /// </summary>
    /// <param name="table">The table.</param>
    /// <param name="columns">The columns, each with what it may hold.</param>
    /// <param name="noneLeft">What is said when there are too few.</param>
    public static string Combinations(
        string table,
        IReadOnlyList<(string Column, string Candidates)> columns,
        string noneLeft
    )
    {
        var values = string.Join(", ", columns.Select((_, i) => $"c{i}.value AS v{i}"));
        var domains = string.Join(
            " CROSS JOIN ",
            columns.Select((x, i) => $"({x.Candidates}) c{i}(value)")
        );
        var assigned = string.Join(", ", columns.Select((x, i) => $"\"{x.Column}\" = p.v{i}"));

        return $"""
            IF (SELECT count(*) FROM {table}) > (SELECT count(*) FROM {domains}) THEN RAISE EXCEPTION '{noneLeft}'; END IF;
            UPDATE {table} AS t SET {assigned}
            FROM (SELECT ctid AS row_id, row_number() OVER (ORDER BY ctid) AS n FROM {table}) d
            JOIN (SELECT {values}, row_number() OVER () AS n FROM {domains}) p ON p.n = d.n
            WHERE t.ctid = d.row_id;
            """;
    }

    /// <summary>
    /// Gives each row that holds one value in two columns another one in the second; the SQL fails with
    /// <paramref name="noneLeft"/> when no value is left for a row.
    /// </summary>
    public static string Unequal(
        string table,
        string left,
        string right,
        string candidates,
        bool isUnique,
        string noneLeft
    )
    {
        var free = isUnique
            ? $" AND v.value NOT IN (SELECT \"{right}\" FROM {table} WHERE \"{right}\" IS NOT NULL)"
            : "";

        // One row at a time, for a value that is taken is not free for the next.
        return $"""
             DECLARE r record; BEGIN
              FOR r IN SELECT ctid AS row_id, "{left}" AS other FROM {table} WHERE "{left}" = "{right}" LOOP
                UPDATE {table} SET "{right}" = (SELECT v.value FROM ({candidates}) v(value) WHERE v.value <> r.other{free} ORDER BY v.value LIMIT 1) WHERE ctid = r.row_id;
              END LOOP;
              IF EXISTS (SELECT 1 FROM {table} WHERE "{right}" IS NULL) THEN RAISE EXCEPTION '{noneLeft}'; END IF;
            END;
            """;
    }

    /// <summary>Points each row where a reference holds <c>NULL</c> at a row of its target.</summary>
    public static string Reference(
        string table,
        string column,
        string target,
        string key,
        bool isUnique
    ) => Assigned(table, column, CandidatesOf(target, key), isUnique);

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
