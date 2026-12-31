using System.Text.RegularExpressions;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Issue #231: a check that the database has under another name is told with the statement that renames it, which a
/// scalar of several tables needs, as it cannot take the name that each of them has.
/// </summary>
public sealed partial class CheckOfAnotherNameConformanceTests
{
    private const string Declared = """
        module app
        scalar Status extending String @one_of("Open", "Closed")
        @table("orders") entity Order { id: Int @primary; status: Status }
        @table("invoices") entity Invoice { id: Int @primary; status: Status }
        """;

    private const string MadeByHand = """
        CREATE SCHEMA app;
        CREATE TABLE app.orders (id integer PRIMARY KEY, status text NOT NULL CHECK (status IN ('Open', 'Closed')));
        CREATE TABLE app.invoices (id integer PRIMARY KEY, status text NOT NULL CHECK (status IN ('Open', 'Closed')));
        """;

    // The one of docs/guides/existing-databases.md, which a database made by the migrations runs too.
    private const string Renaming = """
        postgres::sql {
          DO $$ BEGIN
            IF EXISTS (
              SELECT FROM pg_constraint
              WHERE conrelid = 'app.orders'::regclass AND conname = 'orders_status_check'
            ) THEN
              ALTER TABLE app.orders RENAME CONSTRAINT orders_status_check TO orders_status_oneof;
            END IF;

            IF EXISTS (
              SELECT FROM pg_constraint
              WHERE conrelid = 'app.invoices'::regclass AND conname = 'invoices_status_check'
            ) THEN
              ALTER TABLE app.invoices RENAME CONSTRAINT invoices_status_check TO invoices_status_oneof;
            END IF;
          END $$;
        }
        """;

    // The migration that 'create' writes for the schema.
    private static readonly string Schema = Written();

    [Test]
    public async Task The_statements_of_the_message_rename_the_checks_of_one_scalar_in_two_tables()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await database.ExecuteAsync(MadeByHand);
        await BaselineAsync(database, Schema);

        var status = await StatusAsync(database, Schema);

        await Assert.That(status.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(status.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM645"]);

        var statements = Renames()
            .Matches(string.Join('\n', status.Divergences.Select(x => x.Message)))
            .Select(x => x.Groups[1].Value)
            .ToList();

        await Assert
            .That(statements)
            .IsEquivalentTo([
                "ALTER TABLE \"app\".\"orders\" RENAME CONSTRAINT \"orders_status_check\" TO \"orders_status_oneof\";",
                "ALTER TABLE \"app\".\"invoices\" RENAME CONSTRAINT \"invoices_status_check\" TO \"invoices_status_oneof\";",
            ]);

        foreach (var statement in statements)
        {
            await database.ExecuteAsync(statement);
        }

        var renamed = await StatusAsync(database, Schema);

        await Assert.That(renamed.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(renamed.Warnings).IsEmpty();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_migration_renames_them_where_they_are_and_runs_on_a_new_database(
        bool isMadeByHand
    )
    {
        await using var database = await AppliedDatabase.CreateAsync();

        if (isMadeByHand)
        {
            await database.ExecuteAsync(MadeByHand);
            await BaselineAsync(database, Schema);
        }

        var report = await new MigrationApplier(
            database.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(Directory([Schema, Renaming]));

        var status = await StatusAsync(database, Schema, Renaming);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
    }

    [Test]
    public async Task Sqlite_renames_no_constraint_and_is_told_to_write_the_table_again()
    {
        await using var database = SqliteAppliedDatabase.Create();

        await database.ExecuteAsync(
            """
            CREATE TABLE "orders" (id INTEGER NOT NULL PRIMARY KEY, status TEXT NOT NULL
              CONSTRAINT orders_status_check CHECK (status IN ('Open', 'Closed')));
            CREATE TABLE "invoices" (id INTEGER NOT NULL PRIMARY KEY, status TEXT NOT NULL
              CONSTRAINT invoices_status_check CHECK (status IN ('Open', 'Closed')));
            """
        );

        var directory = SqliteDirectory([Schema]);

        var recorded = await new MigrationRecorder(
            directory,
            database.DataSource,
            AppliedDatabase.ToolVersion
        ).BaselineAsync();

        var status = await new MigrationStatusReader(
            directory.Directory,
            SqliteMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

        var messages = string.Join('\n', status.Divergences.Select(x => x.Message));

        await Assert.That(recorded.Refusal?.Message).IsNull();
        await Assert.That(status.Standing).IsEqualTo(Standing.Diverged);

        await Assert
            .That(messages)
            .Contains("rebuild \"orders\" with CONSTRAINT \"orders_status_oneof\"")
            .And.Contains("rebuild \"invoices\" with CONSTRAINT \"invoices_status_oneof\"")
            .And.DoesNotContain("RENAME CONSTRAINT");
    }

    private static async Task BaselineAsync(AppliedDatabase database, string schema)
    {
        var report = await new MigrationRecorder(
            Directory([schema]),
            database.DataSource,
            AppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(report.Refusal?.Message).IsNull();
    }

    private static async Task<MigrationStatus> StatusAsync(
        AppliedDatabase database,
        params string[] texts
    ) =>
        await new MigrationStatusReader(
            Directory(texts).Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

    private static string Written()
    {
        using var project = new AuthoredProject();

        return project.Create(Declared);
    }

    [GeneratedRegex("Run: (ALTER TABLE [^;]* RENAME CONSTRAINT [^;]*;)")]
    private static partial Regex Renames();
}
