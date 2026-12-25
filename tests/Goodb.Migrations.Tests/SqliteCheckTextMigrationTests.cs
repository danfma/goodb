using System.Text.Json;
using Goodb.Abstractions.Migrations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests;

/// <summary>
/// The SQLite text of a check is no part of what a constraint is: it must not drop and add one, nor change the hash of
/// an artifact that has none.
/// </summary>
public sealed class SqliteCheckTextMigrationTests
{
    [Test]
    public async Task A_check_that_only_gains_a_SQLite_text_is_no_change()
    {
        var diff = SchemaDiffer.Diff(Accounts(Check(null)), Accounts(Check("\"a\" > 1")));

        await Assert.That(diff.IsEmpty).IsTrue();
    }

    [Test]
    public async Task A_check_without_a_SQLite_text_is_written_as_before()
    {
        var json = JsonSerializer.Serialize(Check(null));

        await Assert.That(json).DoesNotContain("SqliteCheckSql");
    }

    private static ConstraintSnapshot Check(string? sqlite) =>
        new(ConstraintSnapshotKind.Check, "account_check", [], "\"a\" > 0")
        {
            SqliteCheckSql = sqlite,
        };

    private static SchemaSnapshot Accounts(ConstraintSnapshot constraint) =>
        Fixtures.Snapshot(
            Fixtures.Table("bank", "account", [Fixtures.Col("a", "Int")], [constraint])
        );
}
