using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Planning;
using Goodb.Migrations.Status;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A function of the module that has a name of the language (105) and leaves the schema: what called it calls the language in
/// both databases, before the migrations drop the function and after.
/// </summary>
public sealed class FormerFunctionMigrationConformanceTests
{
    // Each gives another value than the function of the language, so that the database tells which one is called.
    private const string Functions = """
        function lower(value: String): String = postgres::"md5", sqlite::"hex"
        function now(): DateTime = postgres::"pg_postmaster_start_time", sqlite::"datetime"

        """;

    private const string Entity = """
        entity Shop {
          id: Int @primary
          name: String
          at: DateTime @default(now())
          rules { unique(lower(name)) }
        }
        """;

    private const string DefinitionsOnPostgreSql = """
        SELECT substring(pg_get_expr(i.indexprs, i.indrelid) from '^[a-z0-9]+'),
               (SELECT pg_get_expr(d.adbin, d.adrelid) FROM pg_attrdef d WHERE d.adrelid = i.indrelid)
        FROM pg_index i
        WHERE i.indrelid = 'shop.shop'::regclass AND i.indexprs IS NOT NULL
        """;

    private const string DefinitionOnSqlite = """
        SELECT instr(sql, 'strftime(') > 0, instr(sql, 'datetime(') > 0
        FROM sqlite_master
        WHERE type = 'table' AND name = 'shop.shop'
        """;

    [Test]
    public async Task What_called_the_function_calls_the_language_in_the_database()
    {
        var made = Created([], "module shop\n" + Functions + Entity);
        var changed = Created([made], "module shop\n" + Entity);
        const string dropped = "module shop\ndrop function lower\ndrop function now\n";

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        await AppliesAsync(postgres, made);
        await sqlite.AppliesAsync(made);

        await Assert
            .That(await postgres.RowsAsync(DefinitionsOnPostgreSql))
            .IsEquivalentTo(["md5|pg_postmaster_start_time()"]);

        var texts = new[] { made, changed, dropped };
        await AppliesAsync(postgres, texts);
        await sqlite.AppliesAsync(texts);

        await Assert
            .That(await postgres.RowsAsync(DefinitionsOnPostgreSql))
            .IsEquivalentTo(["lower|now()"]);

        // The default of the language is a 'strftime', where the function of the module was a 'datetime'.
        await Assert.That(await sqlite.RowsAsync(DefinitionOnSqlite)).IsEquivalentTo(["1|0"]);

        await postgres.ExecuteAsync(Insert("shop.shop", 1, "Ab"));
        await sqlite.ExecuteAsync(Insert("\"shop.shop\"", 1, "Ab"));

        // The two names are one in lower case, and two for the functions that the module had.
        await Assert
            .That(async () => await postgres.ExecuteAsync(Insert("shop.shop", 2, "aB")))
            .Throws<Exception>()
            .WithMessageContaining("duplicate key");

        await Assert
            .That(async () => await sqlite.ExecuteAsync(Insert("\"shop.shop\"", 2, "aB")))
            .Throws<Exception>()
            .WithMessageContaining("UNIQUE");

        foreach (
            var status in new[]
            {
                await IndexDrift.StatusAsync(postgres, texts),
                await IndexDrift.StatusAsync(sqlite, texts),
            }
        )
        {
            await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
            await Assert.That(status.Warnings).IsEmpty();
        }
    }

    private static string Insert(string table, int id, string name) =>
        $"INSERT INTO {table} (id, name) VALUES ({id}, '{name}')";

    private static async Task AppliesAsync(AppliedDatabase database, params string[] texts)
    {
        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(texts)
        );

        await Assert.That(report.Refusal?.Message).IsNull();
    }

    private static string Created(IReadOnlyList<string> migrations, string schema)
    {
        var project = DeclaredSchema.Read(
            [new SchemaSource("schema/shop.goql", schema, "snake_case")],
            NamingConvention.SnakeCase
        );

        var history = migrations
            .Select((x, i) => MigrationParser.Parse($"migrations/{i + 1:D4}_m.goml", x))
            .ToList();

        return ClosedPlan
            .Of(
                history,
                MigrationReplay.Run(history, NamingConvention.SnakeCase).Final,
                SchemaShape.Of(project.Modules, NamingConvention.SnakeCase),
                NamingConvention.SnakeCase,
                []
            )
            .Text;
    }
}
