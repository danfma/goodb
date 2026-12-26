using System.Globalization;
using Npgsql;

namespace Goodb.Providers.ConformanceTests.Chains;

/// <summary>A column of a table of the database, as its catalogue says it.</summary>
internal sealed record ChainColumn(
    int Number,
    string Name,
    string Type,
    bool IsNotNull,
    bool IsGenerated
);

/// <summary>A foreign key of one column.</summary>
internal sealed record ChainReference(string Column, uint Target, string TargetColumn);

/// <summary>A table of the database, and what holds its rows.</summary>
internal sealed record ChainTable(
    uint Id,
    string Name,
    IReadOnlyList<ChainColumn> Columns,
    IReadOnlyList<ChainReference> References,
    IReadOnlyList<IReadOnlyList<string>> Uniques
);

/// <summary>A value that was in a row, by table, row and column.</summary>
internal readonly record struct ChainCell(uint Table, long Row, int Column);

/// <summary>
/// One connection to the database of a chain. Each table is given a column <c>zz_row</c> that numbers its rows, which
/// no migration knows of, and which <see cref="ForgetRowsAsync"/> takes away before the catalogue is compared.
/// </summary>
internal sealed class ChainDatabase : IAsyncDisposable
{
    private const string Ours =
        "n.nspname !~ '^pg_' AND n.nspname NOT IN ('information_schema', 'goodb', 'zz')";

    private readonly NpgsqlConnection _connection;

    private ChainDatabase(NpgsqlConnection connection) => _connection = connection;

    public static async Task<ChainDatabase> OpenAsync(string connectionString)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var database = new ChainDatabase(connection);
        await database.ExecuteAsync(
            "CREATE SCHEMA IF NOT EXISTS zz; CREATE SEQUENCE IF NOT EXISTS zz.row_number; "
                + "CREATE TABLE IF NOT EXISTS zz.exempt (table_id bigint, column_number int)"
        );

        return database;
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var command = new NpgsqlCommand(sql, _connection);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<List<string?[]>> RowsAsync(string sql)
    {
        await using var command = new NpgsqlCommand(sql, _connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string?[]>();

        while (await reader.ReadAsync())
        {
            var row = new string?[reader.FieldCount];

            for (var i = 0; i < row.Length; i++)
            {
                row[i] = reader.IsDBNull(i)
                    ? null
                    : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture);
            }

            rows.Add(row);
        }

        return rows;
    }

    public async Task<IReadOnlyList<ChainTable>> TablesAsync()
    {
        var tables = await RowsAsync(
            $"""
            SELECT c.oid::bigint, format('"%s"."%s"', n.nspname, c.relname) FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace WHERE c.relkind = 'r' AND {Ours} ORDER BY c.oid
            """
        );

        var columns = await RowsAsync(
            """
            SELECT attrelid::bigint, attnum, attname, format_type(atttypid, atttypmod), attnotnull, attidentity <> ''
            FROM pg_attribute WHERE attnum > 0 AND NOT attisdropped AND attname <> 'zz_row' ORDER BY attrelid, attnum
            """
        );

        var references = await RowsAsync(
            """
            SELECT k.conrelid::bigint, a.attname, k.confrelid::bigint, f.attname FROM pg_constraint k
            JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = k.conkey[1]
            JOIN pg_attribute f ON f.attrelid = k.confrelid AND f.attnum = k.confkey[1]
            WHERE k.contype = 'f'
            """
        );

        var uniques = await RowsAsync(
            """
            SELECT k.conrelid::bigint, string_agg(a.attname, ',') FROM pg_constraint k
            JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = ANY (k.conkey)
            WHERE k.contype IN ('p', 'u') GROUP BY k.conrelid, k.oid
            """
        );

        return
        [
            .. tables.Select(table => new ChainTable(
                Id(table[0]),
                table[1]!,
                [
                    .. columns
                        .Where(x => x[0] == table[0])
                        .Select(x => new ChainColumn(
                            int.Parse(x[1]!, CultureInfo.InvariantCulture),
                            x[2]!,
                            x[3]!,
                            x[4] == "True",
                            x[5] == "True"
                        )),
                ],
                [
                    .. references
                        .Where(x => x[0] == table[0])
                        .Select(x => new ChainReference(x[1]!, Id(x[2]), x[3]!)),
                ],
                [
                    .. uniques
                        .Where(x => x[0] == table[0])
                        .Select(x => (IReadOnlyList<string>)x[1]!.Split(',')),
                ]
            )),
        ];

        static uint Id(string? text) => uint.Parse(text!, CultureInfo.InvariantCulture);
    }

    /// <summary>Numbers the rows of each table that has no number for them.</summary>
    public async Task NumberRowsAsync()
    {
        foreach (var table in await TablesAsync())
        {
            await ExecuteAsync(
                $"ALTER TABLE {table.Name} ADD COLUMN IF NOT EXISTS zz_row bigint NOT NULL DEFAULT nextval('zz.row_number')"
            );
        }
    }

    public async Task<Dictionary<ChainCell, string>> ValuesAsync()
    {
        var values = new Dictionary<ChainCell, string>();

        foreach (var table in await TablesAsync())
        {
            var names = string.Concat(table.Columns.Select(x => $", \"{x.Name}\"::text"));

            foreach (var row in await RowsAsync($"SELECT zz_row{names} FROM {table.Name}"))
            {
                var number = long.Parse(row[0]!, CultureInfo.InvariantCulture);

                // The row is there, whatever its columns hold.
                values[new ChainCell(table.Id, number, 0)] = "row";

                for (var i = 0; i < table.Columns.Count; i++)
                {
                    if (row[i + 1] is { } value)
                    {
                        values[new ChainCell(table.Id, number, table.Columns[i].Number)] = Written(
                            table.Columns[i].Type,
                            value
                        );
                    }
                }
            }
        }

        return values;
    }

    public async Task ForgetRowsAsync()
    {
        foreach (var table in await TablesAsync())
        {
            await ExecuteAsync($"ALTER TABLE {table.Name} DROP COLUMN IF EXISTS zz_row");
        }

        await ExecuteAsync("DROP SCHEMA zz CASCADE");
    }

    public ValueTask DisposeAsync() => _connection.DisposeAsync();

    // A widening changes how a value is written, not the value.
    private static string Written(string type, string value) =>
        type.StartsWith("numeric", StringComparison.Ordinal)
        && value.Contains('.', StringComparison.Ordinal)
            ? value.TrimEnd('0').TrimEnd('.')
            : value.TrimEnd(' ');
}
