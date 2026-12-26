using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Migrations that give a column another type, on PostgreSQL (044).</summary>
public sealed class ColumnTypeMigrationConformanceTests
{
    private const string InText = """
        create module moved;
        create entity Account {
          id: Uuid @primary @postgres::column_type("text");
          code: String @postgres::column_type("varchar(8)") @default("ab") @max_length(8);
          other: Uuid? @default("0F000000-0000-4000-8000-00000000000F");
        }
        create entity Note { id: Int @primary; account: Account; }
        """;

    private const string Native = """
        module moved;
        alter entity Account {
          alter id: Uuid @primary;
          alter code: String @default("ab") @max_length(8);
          alter other: Uuid? @default("0F000000-0000-4000-8000-00000000000F") @postgres::column_type("char(36)");
        }
        """;

    private const string Seed = """
        INSERT INTO moved.account (id) VALUES ('0a000000-0000-4000-8000-00000000000a');
        INSERT INTO moved.note (id, account_id) VALUES (1, '0a000000-0000-4000-8000-00000000000a');
        """;

    [Test]
    public async Task An_existing_table_goes_from_text_to_uuid_with_its_references()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new MigrationApplier(
            PostgreSqlMigrationDatabase.Instance,
            database.DataSource,
            "1"
        );

        await applier.ApplyAsync(Directory(InText), allowDestructive: true);
        await ExecuteAsync(database, Seed);

        var directory = Directory(InText, Native);
        var report = await applier.ApplyAsync(directory, allowDestructive: true);

        await Assert.That(report.Refusal?.Message ?? string.Empty).IsEqualTo(string.Empty);

        var final = directory.InFileOrder.Replay.Final;
        await using var created = await CreatedAsync(final);

        await Assert
            .That(await DifferenceAsync(created, final, database.ConnectionString))
            .IsEqualTo(string.Empty);

        await Assert
            .That(
                await ScalarAsync(
                    database,
                    """
                    SELECT concat_ws(' ', pg_typeof(a.id), pg_typeof(n.account_id), pg_typeof(a.code), a.id, a.code, a.other)
                    FROM moved.account a JOIN moved.note n ON n.account_id = a.id
                    """
                )
            )
            .IsEqualTo(
                "uuid uuid text 0a000000-0000-4000-8000-00000000000a ab 0f000000-0000-4000-8000-00000000000f"
            );
    }

    [Test]
    [Arguments("String", "String @postgres::column_type(\"public.citext\")")]
    [Arguments("String", "String @postgres::column_type(\"varchar(8)\")")]
    [Arguments(
        "String @postgres::column_type(\"varchar(20)\")",
        "String @postgres::column_type(\"varchar(8)\")"
    )]
    public async Task A_change_that_may_refuse_or_lose_values_is_not_read(string from, string to)
    {
        var created = $"create module moved; create entity Item {{ id: Int @primary; a: {from}; }}";
        var altered = $"module moved; alter entity Item {{ alter a: {to}; }}";

        await Assert
            .That(() => Directory(created, altered))
            .Throws<InvalidOperationException>()
            .And.HasMessageContaining("ORM252");
    }

    [Test]
    public async Task A_declared_change_runs_what_it_says()
    {
        const string Created =
            "create module moved; create entity Item { id: Int @primary; a: String; }";

        const string Declared = """
            module moved;
            declare {
              alter entity Item { alter a: String @postgres::column_type("public.citext"); }
            } run {
              postgres::sql { ALTER TABLE moved.item ALTER COLUMN a TYPE public.citext; }
              sqlite::sql { SELECT 1; }
            }
            """;

        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new MigrationApplier(
            PostgreSqlMigrationDatabase.Instance,
            database.DataSource,
            "1"
        );
        var directory = Directory(Created, Declared);

        var report = await applier.ApplyAsync(directory, allowDestructive: true);

        await Assert.That(report.Refusal?.Message ?? string.Empty).IsEqualTo(string.Empty);

        var final = directory.InFileOrder.Replay.Final;
        await using var schema = await CreatedAsync(final);

        await Assert
            .That(await DifferenceAsync(schema, final, database.ConnectionString))
            .IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_default_of_a_uuid_in_text_is_in_lower_case_after_the_rows_are_filled()
    {
        const string Created = "create module moved; create entity Item { id: Int @primary; }";

        const string Added = """
            module moved;
            alter entity Item {
              add owner: Uuid @default("0F000000-0000-4000-8000-00000000000F") @postgres::column_type("text")
                = "0A000000-0000-4000-8000-00000000000A";
            }
            """;

        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new MigrationApplier(
            PostgreSqlMigrationDatabase.Instance,
            database.DataSource,
            "1"
        );

        await applier.ApplyAsync(Directory(Created), allowDestructive: true);
        await ExecuteAsync(database, "INSERT INTO moved.item (id) VALUES (1)");
        await applier.ApplyAsync(Directory(Created, Added), allowDestructive: true);
        await ExecuteAsync(database, "INSERT INTO moved.item (id) VALUES (2)");

        await Assert
            .That(
                await ScalarAsync(
                    database,
                    "SELECT string_agg(owner, ' ' ORDER BY id) FROM moved.item"
                )
            )
            .IsEqualTo("0a000000-0000-4000-8000-00000000000a 0f000000-0000-4000-8000-00000000000f");
    }

    private static async Task ExecuteAsync(AppliedDatabase database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string?> ScalarAsync(AppliedDatabase database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);

        return (string?)await command.ExecuteScalarAsync();
    }
}
