using System.IO;
using System.Linq;
using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests;

/// <summary>MigrationRunner create + dry-run — the US1 MVP, exercised without a database (C3).</summary>
public sealed class CreateRunnerTests
{
    private static string TempDir() =>
        Path.Combine(Path.GetTempPath(), "goodb_run_" + System.Guid.NewGuid().ToString("N"));

    // A project with schema files and no table registers a snapshot (031), which is not an order to drop everything.
    [Test]
    public async Task A_schema_of_files_without_a_table_writes_no_migration()
    {
        var dir = TempDir();

        try
        {
            MigrationRunner.Create(Fixtures.TodoV1(), dir, "init");

            var tableless = SchemaSnapshotRegistry.Empty with
            {
                Sources = [new SchemaSource("schema/app.goql", "module todo;", "snake_case")],
            };

            var result = MigrationRunner.Create(tableless, dir, "gone");

            await Assert.That(result.Created).IsFalse();
            await Assert.That(result.Refusal).Contains("declare no table");
            await Assert.That(MigrationChain.Load(dir).Migrations.Count).IsEqualTo(1);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task Create_then_no_op_then_chained_second()
    {
        var dir = TempDir();
        try
        {
            // First create: empty → v1.
            var first = MigrationRunner.Create(Fixtures.TodoV1(), dir, "init");
            await Assert.That(first.Created).IsTrue();
            await Assert.That(first.Migration!.Id).IsEqualTo("0001");
            await Assert.That(first.Migration!.ParentHash).IsEqualTo(Migration.RootParentHash);

            // No change → no-op.
            var none = MigrationRunner.Create(Fixtures.TodoV1(), dir, "noop");
            await Assert.That(none.Created).IsFalse();

            // v1 → v2 chains onto the first.
            var second = MigrationRunner.Create(Fixtures.TodoV2(), dir, "evolve");
            await Assert.That(second.Created).IsTrue();
            await Assert.That(second.Migration!.Id).IsEqualTo("0002");
            await Assert.That(second.Migration!.ParentHash).IsEqualTo(first.Migration!.ContentHash);

            // Chain on disk is valid.
            await Assert.That(MigrationChain.Load(dir).Validate().Count).IsEqualTo(0);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Test]
    public async Task DryRun_renders_postgres_and_reports_sqlite_unsupported()
    {
        var dir = TempDir();
        try
        {
            // A migration that drops a column → SQLite cannot express it.
            MigrationRunner.Create(Fixtures.TodoV2(), dir, "v2");
            var drop = MigrationRunner.Create(Fixtures.TodoV1(), dir, "drop_done"); // v2 → v1 drops "done"
            var migration = drop.Migration!;

            var pg = MigrationRunner.DryRun(migration, DialectId.PostgreSql);
            await Assert.That(pg).Contains("DROP COLUMN");

            var sqlite = MigrationRunner.DryRun(migration, DialectId.Sqlite);
            await Assert.That(sqlite).Contains("unsupported for Sqlite");
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
