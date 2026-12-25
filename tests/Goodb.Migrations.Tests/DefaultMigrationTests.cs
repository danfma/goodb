using System.Linq;
using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.MigrationDdl;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests;

/// <summary>Feature 029: the default of a column.</summary>
public sealed class DefaultMigrationTests
{
    [Test]
    [Arguments(null, "'a'", "SET DEFAULT 'a'")]
    [Arguments("'a'", "'b'", "SET DEFAULT 'b'")]
    [Arguments("'a'", null, "DROP DEFAULT")]
    public async Task A_changed_default_is_an_operation_that_destroys_nothing(
        string? before,
        string? after,
        string change
    )
    {
        var diff = SchemaDiffer.Diff(Snapshot(before), Snapshot(after));

        await Assert.That(diff.IsDestructive).IsFalse();
        await Assert.That(diff.Unsupported).IsEmpty();
        await Assert
            .That(Render(DialectId.PostgreSql, diff.Operations.Single()))
            .IsEqualTo($"ALTER TABLE \"app\".\"t\" ALTER COLUMN \"c\" {change}");
        await Assert.That(Render(DialectId.Sqlite, diff.Operations.Single())).IsNull();
    }

    // The first migration after the members began to be recorded, and a rename that keeps the column.
    [Test]
    [Arguments(null, "state")]
    [Arguments("state", "status")]
    public async Task A_default_that_changes_together_with_the_recorded_member_is_only_the_operation(
        string? before,
        string? after
    )
    {
        var diff = SchemaDiffer.Diff(Held(before, "'a'"), Held(after, "'b'"));

        await Assert.That(diff.Unsupported).IsEmpty();
        await Assert.That(diff.Operations.Single()).IsTypeOf<SetDefaultOperation>();
    }

    [Test]
    public async Task A_changed_type_with_a_default_is_only_reported()
    {
        var after = Fixtures.Snapshot(
            Fixtures.Table("app", "t", [Fixtures.Col("c", "Int", def: "1")])
        );

        var diff = SchemaDiffer.Diff(Snapshot(null), after);

        await Assert.That(diff.Operations).IsEmpty();
        await Assert.That(diff.Unsupported).Count().IsEqualTo(1);
    }

    [Test]
    public async Task The_operation_survives_the_artifact()
    {
        var after = Snapshot("'a'");
        var migration = Migration.Create(
            "0002",
            "default",
            parentHash: "x",
            SchemaDiffer.Diff(Snapshot(null), after),
            after
        );
        var directory = Directory.CreateTempSubdirectory().FullName;
        MigrationArtifactStore.Write(directory, migration);

        var loaded = MigrationArtifactStore.LoadAll(directory).Single();

        await Assert.That(loaded.HashMatches()).IsTrue();
        await Assert.That(loaded.Operations.Single()).IsTypeOf<SetDefaultOperation>();
        Directory.Delete(directory, recursive: true);
    }

    [Test]
    public async Task Sqlite_writes_the_instant_in_parentheses_and_adds_no_column_with_it()
    {
        var column = Fixtures.Col("at", "DateTime", def: "now()");
        var table = Fixtures.Table("app", "t", [column]);

        await Assert
            .That(Render(DialectId.Sqlite, new CreateTableOperation(table)))
            .Contains("DEFAULT (strftime('%Y-%m-%d %H:%M:%f000', 'now'))");
        await Assert
            .That(Render(DialectId.Sqlite, new AddColumnOperation("app", "t", column)))
            .IsNull();
    }

    [Test]
    public async Task Sqlite_writes_a_date_without_its_type()
    {
        var column = Fixtures.Col("day", "Date", def: "DATE '2024-01-02'");

        await Assert
            .That(Render(DialectId.Sqlite, new AddColumnOperation("app", "t", column)))
            .IsEqualTo(
                "ALTER TABLE \"app.t\" ADD COLUMN \"day\" TEXT NOT NULL DEFAULT '2024-01-02'"
            );
    }

    private static SchemaSnapshot Snapshot(string? value) =>
        Fixtures.Snapshot(Fixtures.Table("app", "t", [Fixtures.Col("c", def: value)]));

    private static SchemaSnapshot Held(string? member, string value) =>
        Fixtures.Snapshot(
            Fixtures.Table("app", "t", [Fixtures.Col("c", def: value) with { Member = member }])
        );

    private static string? Render(DialectId dialect, MigrationOperation operation) =>
        MigrationDdlRenderers.For(dialect).Render(operation);
}
