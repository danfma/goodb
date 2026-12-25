using Goodb.Abstractions.Migrations;
using Goodb.Migrations;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Shelf;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 027: a database that already has its tables takes the first migration as applied.</summary>
public sealed class BaselineConformanceTests
{
    private const string Writers =
        "CREATE SCHEMA shelf; "
        + "CREATE TABLE shelf.tbl_writers (writer_pk integer PRIMARY KEY, full_name text NOT NULL UNIQUE); ";

    // The foreign key has a name of its own, and one work refers to no writer: added before the constraint.
    private const string ForeignKeyOfAnotherName =
        Writers
        + "CREATE TABLE shelf.tbl_works (id integer PRIMARY KEY, title text NOT NULL, writer_id integer NOT NULL); "
        + "INSERT INTO shelf.tbl_writers VALUES (1, 'Borges'); "
        + "INSERT INTO shelf.tbl_works VALUES (1, 'Ficciones', 1); "
        + "ALTER TABLE shelf.tbl_works ADD CONSTRAINT legacy_fk FOREIGN KEY (writer_id) "
        + "REFERENCES shelf.tbl_writers (writer_pk); ";

    private const string OrphanRows =
        Writers
        + "CREATE TABLE shelf.tbl_works (id integer PRIMARY KEY, title text NOT NULL, writer_id integer NOT NULL); "
        + "INSERT INTO shelf.tbl_writers VALUES (1, 'Borges'); "
        + "INSERT INTO shelf.tbl_works VALUES (1, 'Ficciones', 1), (2, 'Orphan', 99); ";

    private const string Constraints =
        "SELECT conname, pg_get_constraintdef(oid) FROM pg_constraint "
        + "WHERE connamespace = 'shelf'::regnamespace ORDER BY conname";

    private const string Works = "SELECT id, title, writer_id FROM shelf.tbl_works ORDER BY id";

    [Test]
    [Arguments(ForeignKeyOfAnotherName)]
    [Arguments(OrphanRows)]
    public async Task A_baseline_records_the_first_migration_and_touches_nothing_else(
        string database
    )
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");
        await harness.ExecuteAsync(database);
        var constraints = await harness.RowsAsync(Constraints);
        var works = await harness.RowsAsync(Works);
        using var migrations = new Migrations();
        migrations.Create(Shelf(), "init");

        var result = await Baseline(harness, migrations);

        await Assert.That(result.Refusal).IsNull();
        await Assert.That(result.Recorded).IsEqualTo("0001");

        await Assert
            .That(result.ConstraintsNotFound)
            .IsEquivalentTo(["constraint \"tbl_works_writer_id_fkey\" of \"shelf\".\"tbl_works\""]);

        await Assert.That(await harness.RowsAsync(Constraints)).IsEquivalentTo(constraints);
        await Assert.That(await harness.RowsAsync(Works)).IsEquivalentTo(works);
        await Assert
            .That((await Status(harness, migrations, Shelf())).State)
            .IsEqualTo(MigrationState.UpToDate);
    }

    [Test]
    public async Task One_of_the_baselines_that_start_together_records_the_migration()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");
        await harness.ExecuteAsync(ForeignKeyOfAnotherName);
        using var migrations = new Migrations();
        migrations.Create(Shelf(), "init");

        var results = await Task.WhenAll(
            Enumerable.Range(0, 8).Select(_ => Task.Run(() => Baseline(harness, migrations)))
        );

        await Assert
            .That(results.Select(x => x.Recorded).OfType<string>())
            .IsEquivalentTo(["0001"]);

        await Assert
            .That(results.Count(x => x.Refusal?.Contains("already has migration 0001") == true))
            .IsEqualTo(7);
    }

    // The second migration is the first one that runs.
    [Test]
    public async Task Status_and_apply_go_on_from_the_second_migration()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");
        await harness.ExecuteAsync(ForeignKeyOfAnotherName);
        using var migrations = new Migrations();
        migrations.Create(Shelf(), "init");
        var grown = WithColumn(Shelf(), "tbl_works", "note");
        migrations.Create(grown, "note");

        await Baseline(harness, migrations);

        var pending = await Status(harness, migrations, grown);
        await Assert.That(pending.Pending).IsEquivalentTo(["0002"]);

        await using var dataSource = GoodbPostgres.CreateDataSource(harness.ConnectionString);
        var applied = await MigrationRunner.ApplyAsync(dataSource, migrations.Directory);

        await Assert.That(applied.Refusal).IsNull();
        await Assert.That(applied.Applied).IsEquivalentTo(["0002"]);

        await Assert
            .That(await harness.RowsAsync("SELECT note IS NULL FROM shelf.tbl_works"))
            .IsEquivalentTo(["True"]);

        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddWork(2, "El Aleph", 1);

        await Assert
            .That((await session.WorksOf("Borges").ToListAsync()).Select(x => x.Title))
            .IsEquivalentTo(["Ficciones", "El Aleph"]);
    }

    // What the guide warns of: the model has a foreign key that the database never got under that name.
    [Test]
    public async Task A_later_migration_that_drops_a_constraint_not_found_fails()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");
        await harness.ExecuteAsync(ForeignKeyOfAnotherName);
        using var migrations = new Migrations();
        migrations.Create(Shelf(), "init");

        var without = Shelf() with
        {
            Tables =
            [
                .. Shelf()
                    .Tables.Select(x =>
                        x with
                        {
                            Constraints = [.. x.Constraints.Where(c => c.References is null)],
                        }
                    ),
            ],
        };

        migrations.Create(without, "drop");
        await Baseline(harness, migrations);
        await using var dataSource = GoodbPostgres.CreateDataSource(harness.ConnectionString);

        await Assert
            .That(async () =>
                await MigrationRunner.ApplyAsync(
                    dataSource,
                    migrations.Directory,
                    allowDestructive: true
                )
            )
            .Throws<Npgsql.PostgresException>()
            .WithMessageContaining("tbl_works_writer_id_fkey");
    }

    [Test]
    public async Task A_missing_table_or_column_is_named_and_nothing_changes()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");

        // A column of another case is another column, and a view is not a table.
        await harness.ExecuteAsync(
            "CREATE SCHEMA shelf; "
                + "CREATE TABLE shelf.tbl_writers (writer_pk integer PRIMARY KEY, \"Full_Name\" text); "
                + "CREATE VIEW shelf.tbl_works AS SELECT 1 AS id, 'x' AS title, 1 AS writer_id;"
        );

        using var migrations = new Migrations();
        migrations.Create(Shelf(), "init");

        var result = await Baseline(harness, migrations);

        await Assert.That(result.Recorded).IsNull();
        await Assert
            .That(result.Refusal)
            .Contains("column \"full_name\" of \"shelf\".\"tbl_writers\"");
        await Assert.That(result.Refusal).Contains("table \"shelf\".\"tbl_works\"");
        await Assert.That(result.Refusal).DoesNotContain("writer_pk");

        await Assert
            .That(
                await harness.RowsAsync(
                    "SELECT count(*) FROM pg_tables WHERE tablename = 'goodb_migration_history'"
                )
            )
            .IsEquivalentTo(["0"]);
    }

    [Test]
    public async Task A_history_with_a_migration_refuses_a_baseline()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");
        await harness.ExecuteAsync(OrphanRows);
        using var migrations = new Migrations();
        migrations.Create(Shelf(), "init");
        await Baseline(harness, migrations);

        var again = await Baseline(harness, migrations);

        await Assert.That(again.Recorded).IsNull();
        await Assert.That(again.Refusal).Contains("history already has");

        await Assert
            .That(await harness.RowsAsync("SELECT id FROM goodb_migration_history"))
            .IsEquivalentTo(["0001"]);
    }

    // PostgreSQL cuts a name to 63 bytes, the one it keeps and the one it is asked about.
    [Test]
    public async Task A_constraint_with_a_name_over_63_bytes_is_found()
    {
        var name = new string('k', 70);
        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");
        await harness.ExecuteAsync($"CREATE TABLE public.t (id integer CONSTRAINT {name} UNIQUE);");
        using var migrations = new Migrations();

        var table = new TableSnapshot(
            "public",
            "t",
            [new ColumnSnapshot("id", "Int", false, false, null)],
            [new ConstraintSnapshot(ConstraintSnapshotKind.Unique, name, ["id"], null)]
        );

        migrations.Create(new SchemaSnapshot(1, ["public"], [table]), "init");

        var result = await Baseline(harness, migrations);

        await Assert.That(result.Recorded).IsEqualTo("0001");
        await Assert.That(result.ConstraintsNotFound).IsEmpty();
    }

    [Test]
    public async Task A_baseline_without_a_migration_is_refused()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");
        using var migrations = new Migrations();

        var result = await Baseline(harness, migrations);

        await Assert.That(result.Refusal).Contains("migration create");
    }

    [Test]
    public async Task Sqlite_is_told_that_a_baseline_is_for_PostgreSQL()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("sqlite");
        await using var dataSource = GoodbSqlite.CreateDataSource(harness.ConnectionString);
        using var migrations = new Migrations();
        migrations.Create(Shelf(), "init");

        var result = await MigrationRunner.BaselineAsync(dataSource, migrations.Directory);

        await Assert.That(result.Refusal).Contains("PostgreSQL");
        await Assert
            .That(await harness.RowsAsync("SELECT count(*) FROM sqlite_master"))
            .IsEquivalentTo(["0"]);
    }

    private static async Task<BaselineResult> Baseline(
        ProviderHarness harness,
        Migrations migrations
    )
    {
        await using var dataSource = GoodbPostgres.CreateDataSource(harness.ConnectionString);

        return await MigrationRunner.BaselineAsync(dataSource, migrations.Directory);
    }

    private static async Task<StatusResult> Status(
        ProviderHarness harness,
        Migrations migrations,
        SchemaSnapshot current
    )
    {
        await using var dataSource = GoodbPostgres.CreateDataSource(harness.ConnectionString);

        return await MigrationRunner.StatusAsync(dataSource, migrations.Directory, current);
    }

    // The tables of one module of this assembly, as if it were the whole schema.
    private static SchemaSnapshot Shelf()
    {
        var all = SchemaSnapshotRegistry.Current!;

        return all with
        {
            Schemas = ["shelf"],
            Tables = [.. all.Tables.Where(x => x.Schema == "shelf")],
        };
    }

    private static SchemaSnapshot WithColumn(
        SchemaSnapshot snapshot,
        string table,
        string column
    ) =>
        snapshot with
        {
            Tables =
            [
                .. snapshot.Tables.Select(x =>
                    x.Name == table
                        ? x with
                        {
                            Columns =
                            [
                                .. x.Columns,
                                new ColumnSnapshot(column, "String", false, false, null),
                            ],
                        }
                        : x
                ),
            ],
        };

    private sealed class Migrations : IDisposable
    {
        public string Directory { get; } =
            Path.Combine(Path.GetTempPath(), "goodb_base_" + Guid.NewGuid().ToString("N"));

        public void Create(SchemaSnapshot snapshot, string name) =>
            MigrationRunner.Create(snapshot, Directory, name);

        public void Dispose()
        {
            if (System.IO.Directory.Exists(Directory))
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
        }
    }
}
