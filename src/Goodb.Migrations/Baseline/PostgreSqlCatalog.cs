using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;

namespace Goodb.Migrations.Baseline;

/// <summary>
/// Looks in a PostgreSQL database for what a snapshot names (027). Names are compared exactly, as the generated SQL
/// quotes them, and cut to 63 bytes, as PostgreSQL cuts them.
/// </summary>
internal static class PostgreSqlCatalog
{
    private const string Table =
        "SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace "
        + "WHERE n.nspname = coalesce(nullif($1, '')::name, current_schema()) AND c.relname = $2::name "
        + "AND c.relkind IN ('r', 'p', 'f')";

    private const string Column =
        "SELECT 1 FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid "
        + "JOIN pg_namespace n ON n.oid = c.relnamespace "
        + "WHERE n.nspname = coalesce(nullif($1, '')::name, current_schema()) AND c.relname = $2::name "
        + "AND a.attname = $3::name AND a.attnum > 0 AND NOT a.attisdropped";

    private const string Constraint =
        "SELECT 1 FROM pg_constraint k JOIN pg_class c ON c.oid = k.conrelid "
        + "JOIN pg_namespace n ON n.oid = c.relnamespace "
        + "WHERE n.nspname = coalesce(nullif($1, '')::name, current_schema()) AND c.relname = $2::name "
        + "AND k.conname = $3::name";

    /// <summary>The tables of <paramref name="snapshot"/> that are not there, and the columns of those that are.</summary>
    public static async ValueTask<IReadOnlyList<string>> MissingAsync(
        IDbSession db,
        SchemaSnapshot snapshot,
        CancellationToken ct
    )
    {
        var missing = new List<string>();

        foreach (var table in snapshot.Tables)
        {
            var schema = table.Schema ?? "";

            if (!await FoundAsync(db, Table, [schema, table.Name], ct).ConfigureAwait(false))
            {
                missing.Add($"table {Qualified(table)}");

                continue;
            }

            foreach (var column in table.Columns)
            {
                if (
                    !await FoundAsync(db, Column, [schema, table.Name, column.Name], ct)
                        .ConfigureAwait(false)
                )
                {
                    missing.Add($"column \"{column.Name}\" of {Qualified(table)}");
                }
            }
        }

        return missing;
    }

    /// <summary>The constraints of <paramref name="snapshot"/> that no constraint of their table is named after.</summary>
    public static async ValueTask<IReadOnlyList<string>> UnnamedConstraintsAsync(
        IDbSession db,
        SchemaSnapshot snapshot,
        CancellationToken ct
    )
    {
        var missing = new List<string>();

        foreach (var table in snapshot.Tables)
        {
            foreach (var constraint in table.Constraints)
            {
                string[] names = [table.Schema ?? "", table.Name, constraint.Name];

                if (!await FoundAsync(db, Constraint, names, ct).ConfigureAwait(false))
                {
                    missing.Add($"constraint \"{constraint.Name}\" of {Qualified(table)}");
                }
            }
        }

        return missing;
    }

    private static string Qualified(TableSnapshot table) =>
        table.Schema is null ? $"\"{table.Name}\"" : $"\"{table.Schema}\".\"{table.Name}\"";

    private static async ValueTask<bool> FoundAsync(
        IDbSession db,
        string sql,
        string[] names,
        CancellationToken ct
    )
    {
        var statement = new PreparedStatement(
            sql,
            writer =>
            {
                for (var i = 0; i < names.Length; i++)
                {
                    writer.Write(i + 1, names[i]);
                }
            }
        );

        var found = false;
        var rows = db.QueryAsync(statement, static reader => reader.GetValue<int>(0), ct);

        await foreach (var _ in rows.ConfigureAwait(false))
        {
            found = true;
        }

        return found;
    }
}
