using Goodb.Migrations.Applying;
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
        var applier = new MigrationApplier(database.DataSource, "1");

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
    public async Task A_data_statement_writes_and_finds_values_of_every_column_type()
    {
        const string Created = """
            create module typed_rows;
            create entity Row {
              id: Int @primary;
              native: Uuid @postgres::column_type("uuid");
              plain: Uuid @postgres::column_type("text");
              open: Uuid @postgres::column_type("varchar");
              bounded: Uuid @postgres::column_type("varchar(40)");
              fixed: Uuid @postgres::column_type("char(36)");
              insensitive: String @postgres::column_type("public.citext");
              address: String @postgres::column_type("inet");
              feeling: String @postgres::column_type("mood");
              short: String @postgres::column_type("varchar(8)");
              padded: String @postgres::column_type("char(4)");
              later_key: Uuid? @postgres::column_type("char(36)");
              later_text: String? @postgres::column_type("public.citext");
              later_mood: String? @postgres::column_type("mood");
            }
            create entity Note { id: Uuid @primary @postgres::column_type("char(36)"); row: Row; }
            create entity Reply { id: Int @primary; note: Note; }
            """;

        const string Written = """
            module typed_rows;

            insert Row r {
              r.id = 1
              r.native = "0A000000-0000-4000-8000-00000000000A"
              r.plain = "0B000000-0000-4000-8000-00000000000B"
              r.open = "0C000000-0000-4000-8000-00000000000C"
              r.bounded = "0D000000-0000-4000-8000-00000000000D"
              r.fixed = "0E000000-0000-4000-8000-00000000000E"
              r.insensitive = "Ada"
              r.address = "10.0.0.1"
              r.feeling = "calm"
              r.short = "ab"
              r.padded = "cd"
            }

            insert Note n { n.id = "0F000000-0000-4000-8000-00000000000F", n.row = 1 }
            insert Reply p { p.id = 1, p.note = "0F000000-0000-4000-8000-00000000000F" }

            update Row r
            where r.native == "0A000000-0000-4000-8000-00000000000A"
              && r.plain == "0B000000-0000-4000-8000-00000000000B"
              && r.open == "0C000000-0000-4000-8000-00000000000C"
              && r.bounded == "0D000000-0000-4000-8000-00000000000D"
              && r.fixed == "0E000000-0000-4000-8000-00000000000E"
              && r.insensitive == "ADA"
              && r.address == "10.0.0.1"
              && r.feeling == "calm"
              && r.short == "ab"
              && r.padded == "cd"
            set {
              r.native = "1A000000-0000-4000-8000-00000000000A"
              r.plain = "1B000000-0000-4000-8000-00000000000B"
              r.open = "1C000000-0000-4000-8000-00000000000C"
              r.bounded = "1D000000-0000-4000-8000-00000000000D"
              r.fixed = "1E000000-0000-4000-8000-00000000000E"
              r.insensitive = "Grace"
              r.address = "10.0.0.2"
              r.feeling = "angry"
              r.short = "ef"
              r.padded = "gh"
            }

            update Reply p where p.note.id == "0F000000-0000-4000-8000-00000000000F" set {
              p.note = "0F000000-0000-4000-8000-00000000000F"
            }
            """;

        const string Filled = """
            module typed_rows;

            alter entity Row {
              add filled_native: Uuid @postgres::column_type("uuid") = "2A000000-0000-4000-8000-00000000000A";
              add filled_plain: Uuid @postgres::column_type("text") = "2B000000-0000-4000-8000-00000000000B";
              add filled_open: Uuid @postgres::column_type("varchar") = "2C000000-0000-4000-8000-00000000000C";
              add filled_bounded: Uuid @postgres::column_type("varchar(40)") = "2D000000-0000-4000-8000-00000000000D";
              add filled_fixed: Uuid @postgres::column_type("char(36)") = "2E000000-0000-4000-8000-00000000000E";
              add filled_insensitive: String @postgres::column_type("public.citext") = "Linus";
              add filled_address: String @postgres::column_type("inet") = "10.0.0.3";
              add filled_feeling: String @postgres::column_type("mood") = "bored";
              add filled_short: String @postgres::column_type("varchar(8)") = "ij";
              add filled_padded: String @postgres::column_type("char(4)") = "kl";
              alter later_key: Uuid @postgres::column_type("char(36)") = "3A000000-0000-4000-8000-00000000000A";
              alter later_text: String @postgres::column_type("public.citext") = "Barbara";
              alter later_mood: String @postgres::column_type("mood") = "calm";
            }
            """;

        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new MigrationApplier(database.DataSource, "1");
        var directory = Directory(Created, Written, Filled);

        var report = await applier.ApplyAsync(directory, allowDestructive: true);

        await Assert.That(report.Refusal?.Message ?? string.Empty).IsEqualTo(string.Empty);

        await Assert
            .That(
                await ScalarAsync(
                    database,
                    """
                    SELECT concat_ws(' ', native, plain, open, bounded, fixed, insensitive, address, feeling, short, padded::text,
                        filled_native, filled_plain, filled_open, filled_bounded, filled_fixed, filled_insensitive,
                        filled_address, filled_feeling, filled_short, filled_padded::text,
                        later_key, later_text, later_mood)
                    FROM typed_rows.row
                    """
                )
            )
            .IsEqualTo(
                "1a000000-0000-4000-8000-00000000000a 1b000000-0000-4000-8000-00000000000b "
                    + "1c000000-0000-4000-8000-00000000000c 1d000000-0000-4000-8000-00000000000d "
                    + "1e000000-0000-4000-8000-00000000000e Grace 10.0.0.2 angry ef gh "
                    + "2a000000-0000-4000-8000-00000000000a 2b000000-0000-4000-8000-00000000000b "
                    + "2c000000-0000-4000-8000-00000000000c 2d000000-0000-4000-8000-00000000000d "
                    + "2e000000-0000-4000-8000-00000000000e Linus 10.0.0.3 bored ij kl "
                    + "3a000000-0000-4000-8000-00000000000a Barbara calm"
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
            .And.HasMessageContaining("ORM255");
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

        var applier = new MigrationApplier(database.DataSource, "1");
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

        var applier = new MigrationApplier(database.DataSource, "1");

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
