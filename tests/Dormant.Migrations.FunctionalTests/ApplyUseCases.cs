using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Dormant.Abstractions.Providers;
using Dormant.Abstractions.Querying;
using Dormant.Migrations;
using Dormant.Migrations.FunctionalTests.Infra;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Dormant.Migrations.FunctionalTests;

/// <summary>
/// US2 (apply) + US3 (status) end-to-end against real PostgreSQL (Testcontainers). Each test uses a
/// unique schema + migrations dir so the shared database is collision-free under parallel execution.
/// </summary>
// Serialized: these tests run concurrent DDL against one shared PostgreSQL container; PostgreSQL's
// catalog (pg_type/pg_namespace) does not tolerate fully-parallel CREATE SCHEMA/TABLE, so we run the
// migration apply/status cases one at a time (each still isolated by a unique schema).
[NotInParallel]
public sealed class ApplyUseCases
{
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
        var dir = PostgresFixture.NewMigrationsDir();
        try
        {
            MigrationRunner.Create(PostgresFixture.V1(schema), dir, "init");
            MigrationRunner.Create(PostgresFixture.V2(schema), dir, "evolve");

            await using var ds = await PostgresFixture.OpenDataSourceAsync();
            await PostgresFixture.ResetHistoryAsync(ds);
            var result = await MigrationRunner.ApplyAsync(ds, dir);

            await Assert.That(result.Refusal).IsNull();
            await Assert.That(result.Applied).IsEquivalentTo(FirstTwo);
            // The DDL really ran: the v2-added column + table exist in the live catalog.
            await Assert.That(await CountColumnAsync(ds, schema, "todo", "done")).IsEqualTo(1);
            await Assert.That(await CountColumnAsync(ds, schema, "todo_list", "name")).IsEqualTo(1);

            // Status is up-to-date (current model == head snapshot).
            var status = await MigrationRunner.StatusAsync(ds, dir, PostgresFixture.V2(schema));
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
        var dir = PostgresFixture.NewMigrationsDir();
        try
        {
            MigrationRunner.Create(PostgresFixture.V1(schema), dir, "init");
            MigrationRunner.Create(PostgresFixture.V2(schema), dir, "evolve");
            await using var ds = await PostgresFixture.OpenDataSourceAsync();
            await PostgresFixture.ResetHistoryAsync(ds);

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
        var dir = PostgresFixture.NewMigrationsDir();
        try
        {
            MigrationRunner.Create(PostgresFixture.V1(schema), dir, "init");
            await using var ds = await PostgresFixture.OpenDataSourceAsync();
            await PostgresFixture.ResetHistoryAsync(ds);

            var status = await MigrationRunner.StatusAsync(ds, dir, PostgresFixture.V1(schema));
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
        var dir = PostgresFixture.NewMigrationsDir();
        try
        {
            MigrationRunner.Create(PostgresFixture.V1(schema), dir, "init");
            await using var ds = await PostgresFixture.OpenDataSourceAsync();
            await PostgresFixture.ResetHistoryAsync(ds);
            await MigrationRunner.ApplyAsync(ds, dir);

            // Model advanced to V2 but no migration captured it.
            var status = await MigrationRunner.StatusAsync(ds, dir, PostgresFixture.V2(schema));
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
        var dir = PostgresFixture.NewMigrationsDir();
        try
        {
            // Chain: V1 → V2 → back to V1 (the third migration drops "done" + todo_list = destructive).
            MigrationRunner.Create(PostgresFixture.V1(schema), dir, "init");
            MigrationRunner.Create(PostgresFixture.V2(schema), dir, "evolve");
            MigrationRunner.Create(PostgresFixture.V1(schema), dir, "shrink");

            await using var ds = await PostgresFixture.OpenDataSourceAsync();
            await PostgresFixture.ResetHistoryAsync(ds);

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

    private static void CleanUp(string dir)
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
