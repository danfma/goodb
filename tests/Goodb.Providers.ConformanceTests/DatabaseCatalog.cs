using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// What a database says it holds, one line for each thing, read from its catalog: two databases whose tables are the
/// same give the same lines, however the statements that made them were written.
/// </summary>
internal static class DatabaseCatalog
{
    private static readonly Regex ColumnPlace = new(
        @"^(column \S+) \d+ ",
        RegexOptions.None,
        TimeSpan.FromSeconds(1)
    );

    private const string PostgreSql = """
        SELECT 'schema ' || nspname FROM pg_namespace
        WHERE nspname !~ '^pg_' AND nspname <> 'information_schema'
        UNION ALL
        SELECT format('column %s.%s %s %s %s notnull=%s identity=%s default=%s collation=%s', n.nspname, c.relname,
            a.attnum, a.attname, format_type(a.atttypid, a.atttypmod), a.attnotnull, a.attidentity,
            pg_get_expr(d.adbin, d.adrelid), o.collname)
        FROM pg_attribute a
        JOIN pg_class c ON c.oid = a.attrelid AND c.relkind = 'r'
        JOIN pg_namespace n ON n.oid = c.relnamespace AND n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'
        LEFT JOIN pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
        LEFT JOIN pg_collation o ON o.oid = a.attcollation
        WHERE a.attnum > 0 AND NOT a.attisdropped
        UNION ALL
        SELECT format('constraint %s.%s %s %s %s', n.nspname, c.relname, k.conname, k.contype,
            pg_get_constraintdef(k.oid))
        FROM pg_constraint k
        JOIN pg_class c ON c.oid = k.conrelid
        JOIN pg_namespace n ON n.oid = c.relnamespace AND n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'
        UNION ALL
        SELECT format('index %s.%s %s', schemaname, tablename, indexdef) FROM pg_indexes
        WHERE schemaname !~ '^pg_' AND schemaname <> 'information_schema'
          -- Those of tables, as the columns are: a view that keeps its rows has indexes too (099).
          AND NOT EXISTS (SELECT 1 FROM pg_matviews m WHERE m.schemaname = pg_indexes.schemaname AND m.matviewname = pg_indexes.tablename)
        """;

    // The type of the sequence behind a numbered column, which its own catalog holds.
    private const string Sequences = """
        SELECT format('sequence %s.%s %s', n.nspname, c.relname, format_type(s.seqtypid, NULL))
        FROM pg_sequence s
        JOIN pg_depend d ON d.objid = s.seqrelid AND d.deptype = 'i'
        JOIN pg_class c ON c.oid = d.refobjid
        JOIN pg_namespace n ON n.oid = c.relnamespace
        """;

    /// <summary>
    /// As <see cref="OfPostgreSqlAsync"/>, without the place of a column in its table, which a change cannot give
    /// (031, "but for column order"), with the type of each numbering, and without the history of migrations.
    /// </summary>
    public static async Task<List<string>> OfChangedPostgreSqlAsync(string connectionString)
    {
        var lines = await LinesAsync(connectionString, PostgreSql);
        lines.AddRange(await LinesAsync(connectionString, Sequences));

        return
        [
            .. lines
                .Where(x =>
                    x != "schema goodb"
                    && !x.Contains("goodb.migration_history", StringComparison.Ordinal)
                )
                .Select(x => ColumnPlace.Replace(x, "$1 "))
                .Order(StringComparer.Ordinal),
        ];
    }

    public static async Task<List<string>> OfPostgreSqlAsync(string connectionString) =>
        [.. (await LinesAsync(connectionString, PostgreSql)).Order(StringComparer.Ordinal)];

    private static async Task<List<string>> LinesAsync(string connectionString, string query)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = query;
        await using var reader = await command.ExecuteReaderAsync();
        var lines = new List<string>();

        while (await reader.ReadAsync())
        {
            lines.Add(reader.GetString(0));
        }

        return lines;
    }

    public static async Task<List<string>> OfSqliteAsync(string connectionString)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();

        var tables = await RowsAsync(
            connection,
            "SELECT name, sql FROM sqlite_schema WHERE type = 'table' AND name NOT LIKE 'sqlite_%'"
        );

        var lines = new List<string>();

        foreach (var table in tables)
        {
            var name = table[0];
            var quoted = "'" + name.Replace("'", "''") + "'";

            foreach (
                var column in await RowsAsync(
                    connection,
                    $"SELECT * FROM pragma_table_xinfo({quoted})"
                )
            )
            {
                lines.Add($"column {name} {string.Join('|', column)}");
            }

            foreach (
                var key in await RowsAsync(
                    connection,
                    $"SELECT * FROM pragma_foreign_key_list({quoted})"
                )
            )
            {
                lines.Add($"foreign key {name} {string.Join('|', key)}");
            }

            foreach (
                var index in await RowsAsync(
                    connection,
                    $"SELECT name, \"unique\", origin, partial FROM pragma_index_list({quoted})"
                )
            )
            {
                var columns = await RowsAsync(
                    connection,
                    $"SELECT seqno, name, \"desc\", coll, key FROM pragma_index_xinfo('{index[0].Replace("'", "''")}')"
                );

                lines.Add(
                    $"index {name} {string.Join('|', index)} {string.Join(';', columns.Select(x => string.Join('|', x)))}"
                );
            }

            lines.AddRange(OnlyInTheStatement(table[1]).Select(x => $"declared {name} {x}"));
        }

        return [.. lines.Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The catalog of SQLite without what two databases of one schema may differ in (031, FR-010): the order of the
    /// columns, and the names of unique constraints, keys and foreign keys.
    /// </summary>
    public static async Task<List<string>> OfMigratedSqliteAsync(string connectionString)
    {
        var lines = await OfSqliteAsync(connectionString);

        return
        [
            .. lines
                .Where(x => !x.Contains("migration_history", StringComparison.Ordinal))
                // A foreign key and a key are said by the pragmas, whether they stand on their column or after all.
                .Where(x => !IsSaidByAPragma(x))
                .Select(Unnamed)
                .Order(StringComparer.Ordinal),
        ];
    }

    private static bool IsSaidByAPragma(string line) =>
        line.StartsWith("declared ", StringComparison.Ordinal)
        && (
            line.Contains(" FOREIGN KEY (", StringComparison.Ordinal)
            || line.Contains(" PRIMARY KEY (", StringComparison.Ordinal)
        )
        && line.EndsWith(')');

    private static string Unnamed(string line)
    {
        var words = line.Split(' ', 3);

        return words[0] switch
        {
            // cid
            "column" => $"column {words[1]} {words[2][(words[2].IndexOf('|') + 1)..]}",
            // id and seq: the order of the keys of a table
            "foreign" => Regex.Replace(line, @" \d+\|\d+\|", " "),
            // the number of an index that SQLite names itself
            "index" => Regex.Replace(line, @"sqlite_autoindex_\S+?_\d+\|", "autoindex|"),
            _ => Regex.Replace(
                line,
                @"CONSTRAINT ""(?:[^""]|"""")*"" (?=UNIQUE|PRIMARY KEY|FOREIGN KEY)",
                ""
            ),
        };
    }

    // SQLite has no catalog of checks, of the collation of a column or of AUTOINCREMENT, and no name of a constraint:
    // it keeps them in the statement of the table alone, out of which each is taken apart from the others.
    private static IEnumerable<string> OnlyInTheStatement(string sql)
    {
        foreach (var part in Parts(sql))
        {
            if (part.StartsWith("CONSTRAINT ", StringComparison.Ordinal))
            {
                yield return part;
                continue;
            }

            var column = part[..(part.IndexOf('"', 1) + 1)];

            if (part.Contains(" COLLATE ", StringComparison.Ordinal))
            {
                yield return $"{column} is collated {part.Split(" COLLATE ")[1].Split(' ')[0]}";
            }

            if (part.Contains("AUTOINCREMENT", StringComparison.Ordinal))
            {
                yield return $"{column} counts up";
            }
        }
    }

    // The columns and constraints of a CREATE TABLE: what the commas outside of parentheses and quotes separate.
    private static IEnumerable<string> Parts(string sql)
    {
        var start = sql.IndexOf('(', StringComparison.Ordinal) + 1;
        var depth = 0;
        var quote = '\0';

        for (var i = start; i < sql.Length; i++)
        {
            var c = sql[i];

            if (quote != '\0')
            {
                quote = c == quote ? '\0' : quote;
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (depth == 0 && c is ',' or ')')
            {
                yield return sql[start..i].Trim();
                start = i + 1;

                if (c == ')')
                {
                    yield break;
                }
            }
            else if (c == ')')
            {
                depth--;
            }
        }
    }

    private static async Task<List<string[]>> RowsAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string[]>();

        while (await reader.ReadAsync())
        {
            rows.Add([
                .. Enumerable
                    .Range(0, reader.FieldCount)
                    .Select(x => reader.IsDBNull(x) ? "" : reader.GetValue(x).ToString()!),
            ]);
        }

        return rows;
    }
}
