using System.Linq;
using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.MigrationDdl;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests;

/// <summary>Feature 029: a column that the database fills.</summary>
public sealed class GeneratedColumnMigrationTests
{
    private static readonly ColumnSnapshot Key = Fixtures.Col("id", "Long", pk: true) with
    {
        IsGenerated = true,
    };

    private static readonly ColumnSnapshot Plain = Fixtures.Col("id", "Long", pk: true);

    [Test]
    public async Task A_new_table_is_created_with_it()
    {
        var table = Fixtures.Table("shop", "order", [Key]);

        await Assert
            .That(Render(DialectId.PostgreSql, new CreateTableOperation(table)))
            .IsEqualTo(
                "CREATE TABLE IF NOT EXISTS \"shop\".\"order\" (\"id\" bigint NOT NULL PRIMARY KEY GENERATED ALWAYS AS IDENTITY)"
            );
        await Assert
            .That(Render(DialectId.Sqlite, new CreateTableOperation(table)))
            .IsEqualTo(
                "CREATE TABLE IF NOT EXISTS \"shop.order\" (\"id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT)"
            );
    }

    [Test]
    public async Task A_named_key_is_declared_on_the_column_on_sqlite()
    {
        var table = Fixtures.Table(
            "shop",
            "order",
            [Key with { PrimaryKey = false }],
            [new ConstraintSnapshot(ConstraintSnapshotKind.PrimaryKey, "o_key", ["id"], null)]
        );

        await Assert
            .That(Render(DialectId.PostgreSql, new CreateTableOperation(table)))
            .IsEqualTo(
                "CREATE TABLE IF NOT EXISTS \"shop\".\"order\" (\"id\" bigint NOT NULL GENERATED ALWAYS AS IDENTITY, CONSTRAINT \"o_key\" PRIMARY KEY (\"id\"))"
            );
        await Assert
            .That(Render(DialectId.Sqlite, new CreateTableOperation(table)))
            .IsEqualTo(
                "CREATE TABLE IF NOT EXISTS \"shop.order\" (\"id\" INTEGER NOT NULL CONSTRAINT \"o_key\" PRIMARY KEY AUTOINCREMENT)"
            );
    }

    // A key that a constraint of the table names is no key of the column, and SQLite cannot add it either.
    [Test]
    public async Task Sqlite_adds_no_generated_column_to_a_table_that_exists()
    {
        var operation = new AddColumnOperation("shop", "order", Key with { PrimaryKey = false });

        await Assert.That(Render(DialectId.Sqlite, operation)).IsNull();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_column_that_gains_or_loses_the_mark_is_reported_and_not_written(bool gains)
    {
        var before = Fixtures.Snapshot(Fixtures.Table("shop", "order", [gains ? Plain : Key]));
        var after = Fixtures.Snapshot(Fixtures.Table("shop", "order", [gains ? Key : Plain]));

        var diff = SchemaDiffer.Diff(before, after);

        await Assert.That(diff.Operations).IsEmpty();
        await Assert.That(diff.Unsupported.Single().Description).Contains("order.id");
        await Assert.That(diff.Unsupported.Single().Description).Contains("generated");
    }

    [Test]
    public async Task A_column_without_the_mark_is_written_as_before()
    {
        var before = Fixtures.Snapshot(Fixtures.Table("shop", "order", [Plain]));
        var migration = Migration.Create(
            "0001",
            "init",
            parentHash: "",
            SchemaDiffer.Diff(Fixtures.Snapshot(), before),
            before
        );

        var directory = Directory.CreateTempSubdirectory().FullName;
        var json = await File.ReadAllTextAsync(MigrationArtifactStore.Write(directory, migration));

        await Assert.That(json).DoesNotContain("IsGenerated");
        Directory.Delete(directory, recursive: true);
    }

    private static string? Render(DialectId dialect, MigrationOperation operation) =>
        MigrationDdlRenderers.For(dialect).Render(operation);
}
