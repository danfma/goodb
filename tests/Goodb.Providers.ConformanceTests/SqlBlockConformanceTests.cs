using Goodb.SourceGeneration.Parsing.Migrations;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 031: the body of a <c>sql</c> block, cut out of a migration by the parser, runs unchanged on the database it
/// names. Each body writes what its quoted pieces hold, braces included, so that a cut in the wrong place shows.
/// </summary>
public sealed class SqlBlockConformanceTests
{
    // A '--' comment of PostgreSQL ends at a carriage return alone, and an E'…' goes on in the next line. A BEGIN ATOMIC
    // body is left to the tests of the scanner: Npgsql splits what it sends into statements by itself, and cuts one.
    private const string PostgresMigration = """
        sql(postgres) {
          CREATE TABLE "quo}ted" ("{v" text NOT NULL, n integer NOT NULL);
          INSERT INTO "quo}ted" VALUES ('it''s }', 1), (E'a\'}' , 2), (E'b\\', 3), (e'c'
            -- goes on
            '\'}', 4);
          INSERT INTO "quo}ted" VALUES ($$ } ' $$, 5), ($tag$ $$ } $tag$, 6), ($é_1$}$é_1$, 7), ('\', 8);
          /* a /* nested } */ comment } */
          -- a line comment } ' $$
          INSERT INTO "quo}ted" VALUES ((ARRAY['}', '{'])[1], 9);
          DO $$ BEGIN INSERT INTO "quo}ted" VALUES ('}', 10); END $$;
          INSERT INTO "quo}ted" VALUES (U&'\007D', 11), (CASE WHEN true THEN '{' END, 12);
        }
        """;

    private const string SqliteMigration = """
        sql(sqlite) {
          CREATE TABLE `quo}ted` ([{v] text NOT NULL, n integer NOT NULL);
          INSERT INTO "quo}ted" VALUES ('it''s }', 1), ('\', 2), ('$$ }', 3);
          /* not /* nested } */
          -- a line comment } ' [
          CREATE TRIGGER doubled AFTER INSERT ON `quo}ted` WHEN new.n = 4 BEGIN
            INSERT INTO [quo}ted] VALUES (CASE WHEN 1 THEN '{' END, 5);
          END;
          INSERT INTO "quo}ted" VALUES ('}', 4);
        }
        """;

    [Test]
    public async Task A_body_of_postgresql_runs_as_it_is_written()
    {
        var rows = await RowsAfterAsync("postgres", PostgresMigration);

        await Assert
            .That(rows)
            .IsEquivalentTo([
                "it's }",
                "a'}",
                "b\\",
                "c'}",
                " } ' ",
                " $$ } ",
                "}",
                "\\",
                "}",
                "}",
                "}",
                "{",
            ]);
    }

    [Test]
    public async Task A_body_of_sqlite_runs_as_it_is_written()
    {
        var rows = await RowsAfterAsync("sqlite", SqliteMigration);

        await Assert.That(rows).IsEquivalentTo(["it's }", "\\", "$$ }", "}", "{"]);
    }

    // A carriage return alone ends a '--' comment of PostgreSQL, so that the '}' after it closes the block.
    [Test]
    public async Task A_carriage_return_ends_a_line_comment_of_postgresql()
    {
        var file = MigrationParser.Parse(
            "0001_x.goml",
            "sql(postgres) { CREATE TABLE \"quo}ted\" (\"{v\" text, n int); -- x\rINSERT INTO \"quo}ted\" VALUES ('a', 1) -- y\r}"
        );

        var block = (SqlBlock)file.Statements.Single();

        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");
        await harness.ExecuteAsync(block.Body);

        await Assert.That(file.Diagnostics).IsEmpty();
        await Assert
            .That(await harness.RowsAsync("""SELECT "{v" FROM "quo}ted" """))
            .IsEquivalentTo(["a"]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_body_for_both_runs_on_each(string provider)
    {
        var rows = await RowsAfterAsync(
            provider,
            """
            sql {
              CREATE TABLE "quo}ted" ("{v" text NOT NULL, n integer NOT NULL);
              /* } */ INSERT INTO "quo}ted" VALUES ('}', 1); -- }
            }
            """
        );

        await Assert.That(rows).IsEquivalentTo(["}"]);
    }

    // SQLite reads '$name(…)' as one name, whatever stands between the parentheses.
    [Test]
    public async Task A_variable_of_sqlite_holds_what_stands_between_its_parentheses()
    {
        var file = MigrationParser.Parse("0001_x.goml", "sql(sqlite) { SELECT $a(}) }");
        var block = (SqlBlock)file.Statements.Single();

        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = block.Body;
        command.Parameters.AddWithValue("$a(})", "bound");

        await Assert.That(file.Diagnostics).IsEmpty();
        await Assert.That(await command.ExecuteScalarAsync()).IsEqualTo("bound");
    }

    private static async Task<IReadOnlyList<string>> RowsAfterAsync(
        string provider,
        string migration
    )
    {
        var file = MigrationParser.Parse("0001_x.goml", migration);
        var block = (SqlBlock)file.Statements.Single();

        await Assert.That(file.Diagnostics).IsEmpty();

        await using var harness = await ProviderHarness.CreateEmptyAsync(provider);
        await harness.ExecuteAsync(block.Body);

        return await harness.RowsAsync("""SELECT "{v" FROM "quo}ted" ORDER BY n""");
    }
}
