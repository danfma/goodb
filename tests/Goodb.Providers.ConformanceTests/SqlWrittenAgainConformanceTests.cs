using Goodb.Migrations.Applying;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A check or an index in SQL that a migration removes and adds again with the same text, while it renames the column
/// that the text names and gives the old name to another: it is over the column that has the name now.
/// </summary>
public sealed class SqlWrittenAgainConformanceTests
{
    private const string Columns = "id: Int @primary; code: Int; label: Int; other: Int; ";

    private const string Check =
        "create module shop; create entity Item { "
        + Columns
        + "rules { check(\"code > 0\", language: \"sql\", name: \"positive\"); } } ";

    private const string Index =
        "create module shop; create entity Item { "
        + Columns
        + "rules { unique(label, where: \"code > 0\", language: \"sql\", name: \"live\"); } } ";

    private const string Rename = "alter entity Item { rename code to sku; add code: Int?; ";

    private const string CheckAgain =
        "remove check(name: \"positive\"); add check(\"code > 0\", language: \"sql\", name: \"positive\"); }";

    private const string IndexAgain =
        "remove index(name: \"live\"); "
        + "add unique(label, where: \"code > 0\", language: \"sql\", name: \"live\"); }";

    // The removal and the addition in a statement of their own, after that of the columns.
    private const string Apart = "} alter entity Item { ";

    // SQLite builds the table again for the type.
    private const string Retyped = "alter entity Item { alter other: Long; } ";

    [Test]
    [Arguments("", "")]
    [Arguments(Retyped, "")]
    [Arguments("", Apart)]
    public async Task A_check_is_over_the_new_column_on_postgresql(string also, string between)
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(("base", Check), ("again", Rename + between + CheckAgain + " " + also))
        );

        await Assert.That(report.Refusal?.Message).IsNull();

        await database.ExecuteAsync(
            "INSERT INTO shop.item (id, sku, code, label, other) VALUES (1, -1, 1, 1, 1)"
        );

        await Assert
            .That(async () =>
                await database.ExecuteAsync(
                    "INSERT INTO shop.item (id, sku, code, label, other) VALUES (2, 1, -1, 2, 1)"
                )
            )
            .Throws<Exception>();
    }

    [Test]
    [Arguments("", "")]
    [Arguments(Retyped, "")]
    [Arguments("", Apart)]
    public async Task A_check_is_over_the_new_column_on_sqlite(string also, string between)
    {
        await using var database = SqliteAppliedDatabase.Create();

        await database.AppliesAsync(Check, Rename + between + CheckAgain + " " + also);

        await database.ExecuteAsync(
            "INSERT INTO \"shop.item\" (id, sku, code, label, other) VALUES (1, -1, 1, 1, 1)"
        );

        await Assert
            .That(async () =>
                await database.ExecuteAsync(
                    "INSERT INTO \"shop.item\" (id, sku, code, label, other) VALUES (2, 1, -1, 2, 1)"
                )
            )
            .Throws<Exception>();
    }

    [Test]
    [Arguments("", "")]
    [Arguments(Retyped, "")]
    [Arguments("", Apart)]
    public async Task An_index_is_over_the_new_column_on_postgresql(string also, string between)
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(("base", Index), ("again", Rename + between + IndexAgain + " " + also))
        );

        await Assert.That(report.Refusal?.Message).IsNull();

        // Outside the index by the new column, although inside it by the renamed one.
        await database.ExecuteAsync(
            "INSERT INTO shop.item (id, sku, code, label, other) VALUES (1, 1, -1, 7, 1), (2, 1, -1, 7, 1)"
        );

        await Assert
            .That(async () =>
                await database.ExecuteAsync(
                    "INSERT INTO shop.item (id, sku, code, label, other) VALUES (3, -1, 1, 8, 1), (4, -1, 1, 8, 1)"
                )
            )
            .Throws<Exception>();
    }

    [Test]
    [Arguments("", "")]
    [Arguments(Retyped, "")]
    [Arguments("", Apart)]
    public async Task An_index_is_over_the_new_column_on_sqlite(string also, string between)
    {
        await using var database = SqliteAppliedDatabase.Create();

        await database.AppliesAsync(Index, Rename + between + IndexAgain + " " + also);

        await database.ExecuteAsync(
            "INSERT INTO \"shop.item\" (id, sku, code, label, other) VALUES (1, 1, -1, 7, 1), (2, 1, -1, 7, 1)"
        );

        await Assert
            .That(async () =>
                await database.ExecuteAsync(
                    "INSERT INTO \"shop.item\" (id, sku, code, label, other) VALUES (3, -1, 1, 8, 1), (4, -1, 1, 8, 1)"
                )
            )
            .Throws<Exception>();
    }
}
