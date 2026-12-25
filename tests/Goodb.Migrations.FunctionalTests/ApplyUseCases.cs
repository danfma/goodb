using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Migrations;
using Goodb.Migrations.FunctionalTests.Infra;
using Goodb.Provider.PostgreSql;
using Goodb.Testing.PostgreSql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.FunctionalTests;

/// <summary>
/// US2 (apply) + US3 (status) end-to-end against real PostgreSQL (Testcontainers). Each test has a database of its
/// own, so that its migration history is not another test's, and a migrations directory of its own.
/// </summary>
public sealed class ApplyUseCases
{
    private static readonly string[] First = ["0001"];
    private static readonly string[] Second = ["0002"];
    private static readonly string[] FirstTwo = ["0001", "0002"];
    private static readonly string[] Third = ["0003"];

    private static string NewSchema() => "t" + Guid.NewGuid().ToString("N");

    private static async Task<int> CountColumnAsync(
        IDataSource ds,
        string schema,
        string table,
        string column
    )
    {
        await using var db = await ds.OpenAsync();
        await db.BeginAsync();

        var sql =
            "SELECT count(*) FROM information_schema.columns WHERE "
            + $"table_schema = '{schema}' AND table_name = '{table}' AND column_name = '{column}'";

        long n = 0;

        await foreach (
            var c in db.QueryAsync(new PreparedStatement(sql), static r => r.GetValue<long>(0))
        )
        {
            n = c;
        }

        await db.CommitAsync();
        return (int)n;
    }

    [Test]
    public async Task Apply_chain_creates_schema_and_records_history()
    {
        var schema = NewSchema();
        var dir = SnapshotFixtures.NewMigrationsDir();

        try
        {
            MigrationRunner.Create(SnapshotFixtures.V1(schema), dir, "init");
            MigrationRunner.Create(SnapshotFixtures.V2(schema), dir, "evolve");

            await using var database = await PostgresDatabase.CreateAsync();
            await using var ds = GoodbPostgres.CreateDataSource(database.ConnectionString);
            var result = await MigrationRunner.ApplyAsync(ds, dir);

            await Assert.That(result.Refusal).IsNull();
            await Assert.That(result.Applied).IsEquivalentTo(FirstTwo);
            // The DDL really ran: the v2-added column + table exist in the live catalog.
            await Assert.That(await CountColumnAsync(ds, schema, "todo", "done")).IsEqualTo(1);
            await Assert.That(await CountColumnAsync(ds, schema, "todo_list", "name")).IsEqualTo(1);

            // Status is up-to-date (current model == head snapshot).
            var status = await MigrationRunner.StatusAsync(ds, dir, SnapshotFixtures.V2(schema));
            await Assert.That(status.State).IsEqualTo(MigrationState.UpToDate);
        }
        finally
        {
            CleanUp(dir);
        }
    }

    [Test]
    public async Task Reapply_is_a_noop()
    {
        var schema = NewSchema();
        var dir = SnapshotFixtures.NewMigrationsDir();

        try
        {
            MigrationRunner.Create(SnapshotFixtures.V1(schema), dir, "init");
            MigrationRunner.Create(SnapshotFixtures.V2(schema), dir, "evolve");
            await using var database = await PostgresDatabase.CreateAsync();
            await using var ds = GoodbPostgres.CreateDataSource(database.ConnectionString);

            await MigrationRunner.ApplyAsync(ds, dir);
            var again = await MigrationRunner.ApplyAsync(ds, dir);

            await Assert.That(again.Applied.Count).IsEqualTo(0); // already up to date (SC-003)
            await Assert.That(again.Refusal).IsNull();
        }
        finally
        {
            CleanUp(dir);
        }
    }

    [Test]
    public async Task Status_is_pending_before_apply()
    {
        var schema = NewSchema();
        var dir = SnapshotFixtures.NewMigrationsDir();

        try
        {
            MigrationRunner.Create(SnapshotFixtures.V1(schema), dir, "init");
            await using var database = await PostgresDatabase.CreateAsync();
            await using var ds = GoodbPostgres.CreateDataSource(database.ConnectionString);

            var status = await MigrationRunner.StatusAsync(ds, dir, SnapshotFixtures.V1(schema));
            await Assert.That(status.State).IsEqualTo(MigrationState.Pending);
            await Assert.That(status.Pending).Contains("0001");
        }
        finally
        {
            CleanUp(dir);
        }
    }

    [Test]
    public async Task Status_reports_drift_when_model_changed_without_a_migration()
    {
        var schema = NewSchema();
        var dir = SnapshotFixtures.NewMigrationsDir();

        try
        {
            MigrationRunner.Create(SnapshotFixtures.V1(schema), dir, "init");
            await using var database = await PostgresDatabase.CreateAsync();
            await using var ds = GoodbPostgres.CreateDataSource(database.ConnectionString);
            await MigrationRunner.ApplyAsync(ds, dir);

            // Model advanced to V2 but no migration captured it.
            var status = await MigrationRunner.StatusAsync(ds, dir, SnapshotFixtures.V2(schema));
            await Assert.That(status.State).IsEqualTo(MigrationState.Drift);
        }
        finally
        {
            CleanUp(dir);
        }
    }

    [Test]
    public async Task Destructive_migration_is_gated_then_applied_with_flag()
    {
        var schema = NewSchema();
        var dir = SnapshotFixtures.NewMigrationsDir();

        try
        {
            // Chain: V1 → V2 → back to V1 (the third migration drops "done" + todo_list = destructive).
            MigrationRunner.Create(SnapshotFixtures.V1(schema), dir, "init");
            MigrationRunner.Create(SnapshotFixtures.V2(schema), dir, "evolve");
            MigrationRunner.Create(SnapshotFixtures.V1(schema), dir, "shrink");

            await using var database = await PostgresDatabase.CreateAsync();
            await using var ds = GoodbPostgres.CreateDataSource(database.ConnectionString);

            var gated = await MigrationRunner.ApplyAsync(ds, dir, allowDestructive: false);
            await Assert.That(gated.BlockedDestructive).IsTrue(); // SC-006: not applied silently
            await Assert.That(gated.Applied).IsEquivalentTo(FirstTwo); // non-destructive applied

            var allowed = await MigrationRunner.ApplyAsync(ds, dir, allowDestructive: true);
            await Assert.That(allowed.Applied).IsEquivalentTo(Third);
            await Assert.That(await CountColumnAsync(ds, schema, "todo", "done")).IsEqualTo(0); // dropped
        }
        finally
        {
            CleanUp(dir);
        }
    }

    [Test]
    public async Task Apply_refuses_orphan_rows_and_changes_nothing()
    {
        var schema = NewSchema();
        var dir = SnapshotFixtures.NewMigrationsDir();

        try
        {
            MigrationRunner.Create(SnapshotFixtures.Library(schema, linked: false), dir, "init");
            await using var database = await PostgresDatabase.CreateAsync();
            await using var ds = GoodbPostgres.CreateDataSource(database.ConnectionString);
            await MigrationRunner.ApplyAsync(ds, dir);
            await ExecuteAsync(ds, $"INSERT INTO \"{schema}\".\"book\" VALUES (1, 99)");
            MigrationRunner.Create(SnapshotFixtures.Library(schema, linked: true), dir, "link");

            var refused = await MigrationRunner.ApplyAsync(ds, dir);

            await Assert.That(refused.Applied).IsEmpty();
            await Assert.That(refused.Refusal).Contains($"\"{schema}\".\"book\"");
            await Assert.That(refused.Refusal).Contains("\"author_id\"");
            await Assert.That(refused.Refusal).Contains("\"book_author_id_fkey\"");
            await Assert.That(await CountForeignKeysAsync(ds, schema)).IsEqualTo(0);
            await Assert.That(await CountColumnAsync(ds, schema, "author", "name")).IsEqualTo(0);

            var status = await MigrationRunner.StatusAsync(
                ds,
                dir,
                SnapshotFixtures.Library(schema, linked: true)
            );

            await Assert.That(status.State).IsEqualTo(MigrationState.Pending);
            await Assert.That(await CountRowsAsync(ds, QueryIn(refused.Refusal!))).IsEqualTo(1);

            await ExecuteAsync(ds, $"DELETE FROM \"{schema}\".\"book\"");
            var applied = await MigrationRunner.ApplyAsync(ds, dir);

            await Assert.That(applied.Refusal).IsNull();
            await Assert.That(await CountForeignKeysAsync(ds, schema)).IsEqualTo(1);
            await Assert.That(await CountColumnAsync(ds, schema, "author", "name")).IsEqualTo(1);
        }
        finally
        {
            CleanUp(dir);
        }
    }

    [Test]
    public async Task Apply_creates_and_drops_tables_that_refer_to_each_other()
    {
        var schema = NewSchema();
        var dir = SnapshotFixtures.NewMigrationsDir();

        try
        {
            MigrationRunner.Create(SnapshotFixtures.Teams(schema), dir, "teams");
            MigrationRunner.Create(SnapshotFixtures.Nothing(schema), dir, "disband");
            await using var database = await PostgresDatabase.CreateAsync();
            await using var ds = GoodbPostgres.CreateDataSource(database.ConnectionString);

            var created = await MigrationRunner.ApplyAsync(ds, dir);

            await Assert.That(created.Applied).IsEquivalentTo(First);
            await Assert.That(await CountForeignKeysAsync(ds, schema)).IsEqualTo(2);

            var dropped = await MigrationRunner.ApplyAsync(ds, dir, allowDestructive: true);

            await Assert.That(dropped.Applied).IsEquivalentTo(Second);
            await Assert.That(await CountColumnAsync(ds, schema, "team", "id")).IsEqualTo(0);
        }
        finally
        {
            CleanUp(dir);
        }
    }

    [Test]
    public async Task Apply_removes_a_reference()
    {
        var schema = NewSchema();
        var dir = SnapshotFixtures.NewMigrationsDir();

        try
        {
            MigrationRunner.Create(SnapshotFixtures.Library(schema, linked: true), dir, "init");
            MigrationRunner.Create(SnapshotFixtures.Unrelated(schema), dir, "unlink");
            await using var database = await PostgresDatabase.CreateAsync();
            await using var ds = GoodbPostgres.CreateDataSource(database.ConnectionString);

            var result = await MigrationRunner.ApplyAsync(ds, dir, allowDestructive: true);

            await Assert.That(result.Refusal).IsNull();
            await Assert.That(await CountForeignKeysAsync(ds, schema)).IsEqualTo(0);
            await Assert.That(await CountColumnAsync(ds, schema, "book", "author_id")).IsEqualTo(0);
        }
        finally
        {
            CleanUp(dir);
        }
    }

    private static string QueryIn(string refusal) =>
        refusal.Split('\n').Single(x => x.StartsWith("SELECT ", StringComparison.Ordinal));

    private static async Task<int> CountRowsAsync(IDataSource ds, string query)
    {
        await using var db = await ds.OpenAsync();
        var rows = 0;

        await foreach (var _ in db.QueryAsync(new PreparedStatement(query), static r => 1))
        {
            rows++;
        }

        return rows;
    }

    private static async Task ExecuteAsync(IDataSource ds, string sql)
    {
        await using var db = await ds.OpenAsync();
        await db.ExecuteAsync(new PreparedStatement(sql));
    }

    private static async Task<long> CountForeignKeysAsync(IDataSource ds, string schema)
    {
        await using var db = await ds.OpenAsync();

        var sql =
            "SELECT count(*) FROM information_schema.table_constraints WHERE "
            + $"table_schema = '{schema}' AND constraint_type = 'FOREIGN KEY'";

        return await ScalarAsync(db, sql);
    }

    private static async Task<long> ScalarAsync(IDbSession db, string sql)
    {
        var rows = db.QueryAsync(new PreparedStatement(sql), static r => r.GetValue<long>(0));

        await foreach (var value in rows)
        {
            return value;
        }

        throw new InvalidOperationException("The query returned no row.");
    }

    private static void CleanUp(string dir)
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
