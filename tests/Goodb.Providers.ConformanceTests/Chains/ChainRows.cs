using Npgsql;

namespace Goodb.Providers.ConformanceTests.Chains;

/// <summary>Writes two more rows into each table of a database, as an application of its schema would.</summary>
internal static class ChainRows
{
    private const int Written = 2;

    /// <param name="database">The database.</param>
    /// <param name="unwritten">The tables, and the columns as <c>table.column</c>, that no application writes: kept ones.</param>
    public static async Task WriteAsync(ChainDatabase database, IReadOnlySet<string> unwritten)
    {
        await database.NumberRowsAsync();
        var tables = await database.TablesAsync();
        var written = tables.Where(x => !unwritten.Contains(x.Name)).ToList();

        // The keys are checked by what is written here: each reference is pointed at a row once every table has its rows.
        await database.ExecuteAsync("SET session_replication_role = replica");
        var rows = new List<(ChainTable Table, string Row)>();

        foreach (var table in written)
        {
            for (var i = 0; i < Written; i++)
            {
                if (await InsertAsync(database, table, unwritten) is { } row)
                {
                    rows.Add((table, row));
                }
            }
        }

        foreach (var (table, row) in rows)
        {
            await PointAsync(database, tables, table, row, unwritten);
        }

        await database.ExecuteAsync("SET session_replication_role = origin");
    }

    // Null when the table takes no more rows, as one with a required unique Bool that has both.
    private static async Task<string?> InsertAsync(
        ChainDatabase database,
        ChainTable table,
        IReadOnlySet<string> unwritten
    )
    {
        var next = (await database.RowsAsync($"SELECT count(*) + 1 FROM {table.Name}"))[0][0]!;
        var columns = table
            .Columns.Where(x => !x.IsGenerated && !unwritten.Contains($"{table.Name}.{x.Name}"))
            .ToList();

        // Every third row holds no value where it may.
        var isSparse = int.Parse(next, System.Globalization.CultureInfo.InvariantCulture) % 3 == 0;

        foreach (var leaves in new[] { isSparse, true })
        {
            var values = columns
                .Select(x =>
                    leaves && !x.IsNotNull
                        ? "NULL"
                        : ChainValues.Of(x.Type, next, PlaceOf(table, x))
                )
                .ToList();

            var insert =
                columns.Count == 0
                    ? $"INSERT INTO {table.Name} DEFAULT VALUES"
                    : $"INSERT INTO {table.Name} ({string.Join(", ", columns.Select(x => $"\"{x.Name}\""))}) "
                        + $"VALUES ({string.Join(", ", values)})";

            try
            {
                return (await database.RowsAsync(insert + " RETURNING zz_row"))[0][0];
            }
            catch (PostgresException exception) when (exception.SqlState is "23505" or "23514")
            {
                // Tried again without what may be left out.
            }
        }

        return null;
    }

    private static async Task PointAsync(
        ChainDatabase database,
        IReadOnlyList<ChainTable> tables,
        ChainTable table,
        string row,
        IReadOnlySet<string> unwritten
    )
    {
        foreach (
            var reference in table.References.Where(x =>
                !unwritten.Contains($"{table.Name}.{x.Column}")
            )
        )
        {
            var target = tables.First(x => x.Id == reference.Target);
            var column = table.Columns.First(x => x.Name == reference.Column);

            // Two references to one entity in a row go to two rows of it.
            var place = table
                .References.Where(x => x.Target == reference.Target)
                .ToList()
                .IndexOf(reference);
            var key = $"\"{reference.TargetColumn}\"";

            var free = table.Uniques.Any(x => x is [var only] && only == column.Name)
                ? $"WHERE NOT EXISTS (SELECT 1 FROM {table.Name} c WHERE c.\"{column.Name}\" = p.{key} AND c.zz_row <> {row})"
                : "";

            var picked =
                $"(SELECT p.{key} FROM {target.Name} p {free} ORDER BY (p.zz_row + {row} + {place}) % 97, p.zz_row LIMIT 1)";

            var found = await database.RowsAsync($"SELECT {picked}");

            var value =
                found.Count > 0 && found[0][0] is not null ? picked
                : column.IsNotNull ? null
                : "NULL";

            // A 'CASE' of two 'NULL's would be text.
            var assigned =
                value == "NULL"
                    ? value
                    : $"CASE WHEN \"{column.Name}\" IS NULL THEN NULL ELSE {value} END";

            var statement = value is null
                ? $"DELETE FROM {table.Name} WHERE zz_row = {row}"
                : $"UPDATE {table.Name} SET \"{column.Name}\" = {assigned} "
                    + $"WHERE zz_row = {row}";

            try
            {
                await database.ExecuteAsync(statement);
            }
            catch (PostgresException exception) when (exception.SqlState is "23505" or "23514")
            {
                await database.ExecuteAsync($"DELETE FROM {table.Name} WHERE zz_row = {row}");

                return;
            }
        }
    }

    public static int PlaceOf(ChainTable table, ChainColumn column) =>
        table
            .Columns.Where(x => x.Type == column.Type)
            .ToList()
            .FindIndex(x => x.Name == column.Name);
}
