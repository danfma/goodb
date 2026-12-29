using Goodb.Migrations.Applying;
using Goodb.Migrations.Recording;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>079: migrations that write and change the sizes of types, on PostgreSQL.</summary>
public sealed class SizedMigrationConformanceTests
{
    private const string Created = """
        create module sized;
        create entity Account { id: String(8) @primary; name: String(20); price: Decimal(10, 2); }
        create entity Note { id: Int @primary; account: Account; }
        """;

    private const string Seed = """
        INSERT INTO sized.account VALUES ('a', 'Ada', 1.50);
        INSERT INTO sized.note VALUES (1, 'a');
        """;

    private const string ColumnTypes =
        "SELECT string_agg(c.relname || '.' || a.attname || ' ' || format_type(a.atttypid, a.atttypmod), ', ' "
        + "ORDER BY c.relname, a.attnum) FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid "
        + "JOIN pg_namespace n ON n.oid = c.relnamespace "
        + "WHERE n.nspname = 'sized' AND c.relkind = 'r' AND a.attnum > 0";

    private const string Files =
        "SELECT pg_relation_filenode('sized.account') || ' ' || pg_relation_filenode('sized.note')";

    // The size of a key is that of the columns that refer to it.
    [Test]
    public async Task A_larger_size_changes_the_key_and_its_references_without_writing_a_table_anew()
    {
        const string Larger = """
            module sized;
            alter entity Account {
              alter id: String(12) @primary;
              alter name: String(40);
              alter price: Decimal(12, 2);
            }
            """;

        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new MigrationApplier(database.DataSource, "1");
        await applier.ApplyAsync(Directory(Created));
        await ExecuteAsync(database, Seed);
        var before = await ScalarAsync(database, Files);

        var directory = Directory(Created, Larger);
        var report = await applier.ApplyAsync(directory);

        await Assert.That(report.Refusal?.Message ?? string.Empty).IsEqualTo(string.Empty);
        await Assert.That(await ScalarAsync(database, Files)).IsEqualTo(before);

        await Assert
            .That(await ScalarAsync(database, ColumnTypes))
            .IsEqualTo(
                "account.id character varying(12), account.name character varying(40), account.price numeric(12,2), "
                    + "note.id integer, note.account_id character varying(12)"
            );

        var final = directory.InFileOrder.Replay.Final;
        await using var created = await CreatedAsync(final);

        await Assert
            .That(await DifferenceAsync(created, final, database.ConnectionString))
            .IsEqualTo(string.Empty);
    }

    // What the guide says of the changes that read the table.
    [Test]
    [Arguments("alter name: String;", false)]
    [Arguments("alter price: Decimal;", false)]
    [Arguments("alter price: Decimal(13, 3);", true)]
    public async Task Which_changes_write_the_table_anew(string change, bool writes)
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new MigrationApplier(database.DataSource, "1");
        await applier.ApplyAsync(Directory(Created));
        await ExecuteAsync(database, Seed);

        var before = await ScalarAsync(
            database,
            "SELECT pg_relation_filenode('sized.account')::text"
        );

        var report = await applier.ApplyAsync(
            Directory(Created, $"module sized; alter entity Account {{ {change} }}")
        );

        await Assert.That(report.Refusal?.Message ?? string.Empty).IsEqualTo(string.Empty);

        await Assert
            .That(
                await ScalarAsync(database, "SELECT pg_relation_filenode('sized.account')::text")
                    != before
            )
            .IsEqualTo(writes);
    }

    // A smaller size takes a 'declare', whose 'sql' says what becomes of the values that do not fit.
    [Test]
    [Arguments(
        "alter entity Account { alter name: String(2); }",
        "ALTER TABLE sized.account ALTER COLUMN name TYPE varchar(2) USING left(name, 2)",
        "Ad 1.50"
    )]
    [Arguments(
        "alter entity Account { alter price: Decimal(10, 1); }",
        "ALTER TABLE sized.account ALTER COLUMN price TYPE numeric(10,1)",
        "Ada 1.5"
    )]
    public async Task A_smaller_size_is_applied_by_a_declare_alone(
        string change,
        string sql,
        string row
    )
    {
        const string Rows = "SELECT name || ' ' || price FROM sized.account";

        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new MigrationApplier(database.DataSource, "1");
        await applier.ApplyAsync(Directory(Created));
        await ExecuteAsync(database, Seed);

        await Assert
            .That(async () =>
                await applier.ApplyAsync(Directory(Created, "module sized; " + change))
            )
            .Throws<InvalidOperationException>();

        await Assert.That(await ScalarAsync(database, Rows)).IsEqualTo("Ada 1.50");

        var declared =
            $"module sized; declare {{ {change} }} run {{ postgres::sql {{ {sql}; }} sqlite::sql {{ SELECT 1; }} }}";

        var directory = Directory(Created, declared);
        var report = await applier.ApplyAsync(directory);

        await Assert.That(report.Refusal?.Message ?? string.Empty).IsEqualTo(string.Empty);
        await Assert.That(await ScalarAsync(database, Rows)).IsEqualTo(row);

        var final = directory.InFileOrder.Replay.Final;
        await using var created = await CreatedAsync(final);

        await Assert
            .That(await DifferenceAsync(created, final, database.ConnectionString))
            .IsEqualTo(string.Empty);
    }

    [Test]
    [Arguments("character varying(20)", "")]
    [Arguments("character varying(30)", "")]
    [Arguments("character varying", "")]
    [Arguments("text", "")]
    [Arguments("character varying(19)", "ORM436")]
    public async Task An_external_table_holds_the_size_of_a_string(string actual, string code)
    {
        var report = await AppliedOverAsync($"name {actual}, price numeric(10,2)");

        await Assert.That(report.Refusal?.Code ?? string.Empty).IsEqualTo(code);
    }

    [Test]
    [Arguments("numeric(10,2)", "")]
    [Arguments("numeric(12,4)", "")]
    [Arguments("numeric", "")]
    [Arguments("numeric(9,2)", "ORM436")]
    [Arguments("numeric(10,1)", "ORM436")]
    [Arguments("numeric(10,3)", "ORM436")]
    public async Task An_external_table_holds_the_size_of_a_number(string actual, string code)
    {
        var report = await AppliedOverAsync($"name character varying(20), price {actual}");

        await Assert.That(report.Refusal?.Code ?? string.Empty).IsEqualTo(code);
    }

    // Item 4: baseline of a database created by hand with varchar(n) and numeric(p,s), then widening keeps rows.
    [Test]
    public async Task A_database_with_varchar_and_numeric_columns_takes_a_baseline_and_widens()
    {
        const string Larger = """
            module sized;
            alter entity Account {
              alter name: String(40);
              alter price: Decimal(12, 2);
            }
            """;

        await using var database = await AppliedDatabase.CreateAsync();

        await ExecuteAsync(
            database,
            """
            CREATE SCHEMA sized;
            CREATE TABLE sized.account (
              id varchar(8) PRIMARY KEY,
              name varchar(20) NOT NULL,
              price numeric(10,2) NOT NULL
            );
            CREATE TABLE sized.note (
              id integer PRIMARY KEY,
              account_id varchar(8) NOT NULL REFERENCES sized.account (id)
            );
            """ + Seed
        );

        var directory = Directory(Created, Larger);

        var baseline = await new MigrationRecorder(
            directory,
            database.DataSource,
            "1"
        ).BaselineAsync(through: 1);

        await Assert.That(baseline.Refusal?.Message).IsNull();

        var applied = await new MigrationApplier(database.DataSource, "1").ApplyAsync(directory);

        await Assert.That(applied.Refusal?.Message).IsNull();
        await Assert.That(applied.Applied).Count().IsEqualTo(1);

        await Assert
            .That(await ScalarAsync(database, "SELECT name || ' ' || price FROM sized.account"))
            .IsEqualTo("Ada 1.50");

        await Assert
            .That(await ScalarAsync(database, ColumnTypes))
            .IsEqualTo(
                "account.id character varying(8), account.name character varying(40), account.price numeric(12,2), "
                    + "note.id integer, note.account_id character varying(8)"
            );
    }

    [Test]
    public async Task A_baseline_refuses_an_external_table_with_smaller_varchar_or_numeric()
    {
        const string External =
            "create module platform; "
            + "external @table(\"items\") entity platform.Item { id: Int @primary; name: String(20); price: Decimal(10, 2); }";

        await using var database = await AppliedDatabase.CreateAsync();

        await ExecuteAsync(
            database,
            "CREATE SCHEMA platform; CREATE TABLE platform.items (id integer PRIMARY KEY, name varchar(19) NOT NULL, price numeric(10,2) NOT NULL)"
        );

        var report = await new MigrationRecorder(
            Directory(External),
            database.DataSource,
            "1"
        ).BaselineAsync();

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM436");
    }

    // 084: widening a sized primary key keeps @when_deleted(delete) and @when_deleted(null) on its foreign keys.
    [Test]
    public async Task Widening_a_sized_key_keeps_when_deleted_rules()
    {
        const string Initial = """
            create module sized;
            create entity Account { id: String(8) @primary; }
            create entity CascadeNote { id: Int @primary; account: Account @when_deleted(delete); }
            create entity NullNote { id: Int @primary; account: Account? @when_deleted(null); }
            """;

        const string Wider = """
            module sized;
            alter entity Account { alter id: String(12) @primary; }
            """;

        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new MigrationApplier(database.DataSource, "1");
        await applier.ApplyAsync(Directory(Initial));

        await ExecuteAsync(
            database,
            """
            INSERT INTO sized.account VALUES ('a');
            INSERT INTO sized.cascade_note VALUES (1, 'a');
            INSERT INTO sized.null_note VALUES (1, 'a');
            """
        );

        var directory = Directory(Initial, Wider);
        var report = await applier.ApplyAsync(directory);

        await Assert.That(report.Refusal?.Message).IsNull();

        var final = directory.InFileOrder.Replay.Final;
        await using var created = await CreatedAsync(final);

        await Assert
            .That(await DifferenceAsync(created, final, database.ConnectionString))
            .IsEqualTo(string.Empty);

        await ExecuteAsync(database, "DELETE FROM sized.account WHERE id = 'a'");

        await Assert
            .That(await ScalarAsync(database, "SELECT count(*)::text FROM sized.cascade_note"))
            .IsEqualTo("0");

        await Assert
            .That(
                await ScalarAsync(
                    database,
                    "SELECT coalesce(account_id, '<null>') FROM sized.null_note WHERE id = 1"
                )
            )
            .IsEqualTo("<null>");
    }

    // 082: widening a sized column read by a forced policy keeps rows and keeps FORCE ROW LEVEL SECURITY.
    [Test]
    public async Task Widening_a_sized_column_read_by_a_forced_policy_keeps_force()
    {
        const string Initial = """
            create module sized;
            create session tenant: String;
            create entity Item {
              id: Int @primary;
              tenant: String(8);
              price: Decimal(10, 2);

              rules {
                postgres::policy(tenant == session::tenant, force: true);
              }
            }
            """;

        const string Wider = """
            module sized;
            alter entity Item {
              alter tenant: String(16);
              alter price: Decimal(12, 2);
            }
            """;

        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new MigrationApplier(database.DataSource, "1");
        await applier.ApplyAsync(Directory(Initial));

        await ExecuteAsync(
            database,
            "SET row_security = off; INSERT INTO sized.item VALUES (1, 't1', 12.50);"
        );

        var directory = Directory(Initial, Wider);
        var report = await applier.ApplyAsync(directory);

        await Assert.That(report.Refusal?.Message).IsNull();

        await Assert
            .That(
                await ScalarAsync(
                    database,
                    "SELECT relforcerowsecurity::text FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'sized' AND c.relname = 'item'"
                )
            )
            .IsEqualTo("true");

        await Assert
            .That(
                await ScalarAsync(
                    database,
                    "SET row_security = off; SELECT tenant || ' ' || price FROM sized.item WHERE id = 1"
                )
            )
            .IsEqualTo("t1 12.50");

        var final = directory.InFileOrder.Replay.Final;
        await using var created = await CreatedAsync(final);

        await Assert
            .That(await DifferenceAsync(created, final, database.ConnectionString))
            .IsEqualTo(string.Empty);
    }

    private static async Task<ApplyReport> AppliedOverAsync(string columns)
    {
        const string External =
            "create module platform; "
            + "external @table(\"items\") entity platform.Item { id: Int @primary; name: String(20); price: Decimal(10, 2); }";

        await using var database = await AppliedDatabase.CreateAsync();

        await ExecuteAsync(
            database,
            $"CREATE SCHEMA platform; CREATE TABLE platform.items (id integer PRIMARY KEY, {columns})"
        );

        return await new MigrationApplier(database.DataSource, "1").ApplyAsync(Directory(External));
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

        return (await command.ExecuteScalarAsync())?.ToString();
    }
}
