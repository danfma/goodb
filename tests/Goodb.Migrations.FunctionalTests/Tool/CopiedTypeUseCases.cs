using System.Text.RegularExpressions;

namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>
/// A person who writes the SQL of a <c>declare</c> for the columns that the comment over it names has the column types of
/// a database made from the final schema at once.
/// </summary>
[NotInParallel]
public sealed partial class CopiedTypeUseCases
{
    private const string Schema = """
        module crm

        scalar Code extending CODE

        entity Room {
          tenant_id: Uuid
          id: Uuid
          code: Code

          rules {
            primary(tenant_id, id)
            unique(tenant_id, code)
          }
        }

        entity Visit {
          tenant_id: Uuid
          id: Uuid
          room: Room? by (tenant_id shared, code)

          rules {
            primary(tenant_id, id)
          }
        }

        entity Note {
          tenant_id: Uuid
          id: Uuid
          visit: Visit

          rules {
            primary(tenant_id, id)
          }
        }

        entity Hall {
          code: Code @primary
          tags: Set<String>(table: "hall_tag")
        }

        entity Seat {
          hall: Hall
          number: Int

          rules {
            primary(hall, number)
          }
        }

        entity Ticket {
          id: Int @primary
          seat: Seat
        }
        """;

    private const string PostgreSqlColumns = """
        SELECT c.relname || '.' || a.attname || ' ' || format_type(a.atttypid, a.atttypmod)
        FROM pg_attribute a
        JOIN pg_class c ON c.oid = a.attrelid
        WHERE c.relnamespace = 'crm'::regnamespace AND c.relkind = 'r' AND a.attnum > 0 AND NOT a.attisdropped
        ORDER BY 1
        """;

    private const string SqliteColumns = """
        SELECT m.name || '.' || p.name || ' ' || p.type
        FROM sqlite_master m JOIN pragma_table_info(m.name) p
        WHERE m.type = 'table' AND m.name LIKE 'crm.%'
        ORDER BY 1
        """;

    [Test]
    [Arguments(ToolDatabase.PostgreSql)]
    [Arguments(ToolDatabase.Sqlite)]
    public async Task The_columns_that_the_comment_names_are_those_that_the_SQL_has_to_change(
        string provider
    )
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Of("String"));
        using var fresh = new UserSolution();
        fresh.AddProject("App", Of("String(8)"));
        await using var migrated = await ToolDatabase.CreateAsync(provider);
        await using var atOnce = await ToolDatabase.CreateAsync(provider);
        var ana = new ProjectRun(solution, migrated);
        var bia = new ProjectRun(fresh, atOnce);

        await ana.RunAsync("create", "--name", "init");
        await ana.ApplyAsync();
        await bia.RunAsync("create", "--name", "init");
        await bia.ApplyAsync();

        solution.Write("App/schema/app.goql", Of("String(8)"));
        await ana.RunAsync("create", "--name", "shorter");

        var named = Named(ana.Migration("0002_shorter.goml"), provider);
        var sql = migrated.IsSqlite
            ? await RebuildingAsync(migrated, named)
            : [.. named.Select(Altering)];

        var block = migrated.IsSqlite ? "sqlite::sql" : "postgres::sql";
        ana.Edit("0002_shorter.goml", "  todo", $"  {block} {{\n{string.Join("\n", sql)}\n}}");
        await ana.RunAsync("lock");
        await ana.ApplyAsync();

        await Assert.That(await TypesAsync(migrated)).IsEquivalentTo(await TypesAsync(atOnce));
    }

    private static string Of(string code) => Schema.Replace("CODE", code);

    private static List<NamedColumn> Named(string migration, string provider) =>
        [
            .. NamedLine()
                .Matches(migration)
                .Where(x => x.Groups["database"].Value == provider)
                .Select(x => new NamedColumn(
                    x.Groups["table"].Value,
                    x.Groups["column"].Value,
                    x.Groups["type"].Value
                )),
        ];

    private static string Altering(NamedColumn x) =>
        $"ALTER TABLE {x.Table} ALTER COLUMN {x.Column} TYPE {x.Type};";

    // SQLite alters no column, so each table is made again with the CHECK that the comment gives of its column.
    private static async Task<List<string>> RebuildingAsync(
        ToolDatabase database,
        List<NamedColumn> named
    )
    {
        var statements = new List<string>();

        foreach (var table in named.GroupBy(x => x.Table))
        {
            var written = (
                await database.RowsAsync(
                    $"SELECT sql FROM sqlite_master WHERE name = '{table.Key.Trim('"')}'"
                )
            ).Single();

            var checks = table.Select(x =>
                x.Type[x.Type.IndexOf("CHECK", StringComparison.Ordinal)..]
            );

            var copy = $"\"{table.Key.Trim('"')}_new\"";
            var made = written.Replace(table.Key, copy).TrimEnd();

            statements.Add($"{made[..^1]}, {string.Join(", ", checks)});");
            statements.Add($"INSERT INTO {copy} SELECT * FROM {table.Key};");
            statements.Add($"DROP TABLE {table.Key};");
            statements.Add($"ALTER TABLE {copy} RENAME TO {table.Key};");
        }

        return statements;
    }

    // The type of each column, with the size that SQLite holds in a CHECK.
    private static async Task<List<string>> TypesAsync(ToolDatabase database)
    {
        if (!database.IsSqlite)
        {
            return await database.RowsAsync(PostgreSqlColumns);
        }

        var tables = await database.RowsAsync(
            "SELECT name, sql FROM sqlite_master WHERE type = 'table' AND name LIKE 'crm.%'"
        );

        var sizes = tables.SelectMany(table =>
            SizeCheck().Matches(table).Select(x => $"{table[..table.IndexOf('|')]} {x.Value}")
        );

        return [.. await database.RowsAsync(SqliteColumns), .. sizes];
    }

    [GeneratedRegex(
        @"^#   (?<database>\w+): (?<table>\S+)\.(?<column>""\w+"") (?<type>.+?)\r?$",
        RegexOptions.Multiline
    )]
    private static partial Regex NamedLine();

    [GeneratedRegex(@"CHECK \(length\(""\w+""\) <= \d+\)")]
    private static partial Regex SizeCheck();

    private sealed record NamedColumn(string Table, string Column, string Type);
}
