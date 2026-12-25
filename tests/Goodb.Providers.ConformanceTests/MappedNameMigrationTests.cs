using Goodb.Abstractions.Migrations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 027: to a migration, a table or a column that changes its name, or its schema, is one dropped and another
/// added, so it is announced as destructive and held back until that is allowed.
/// </summary>
public sealed class MappedNameMigrationTests
{
    private const string Columns =
        "SELECT table_schema || '.' || table_name || '.' || column_name FROM information_schema.columns "
        + "WHERE table_schema IN ('app', 'legacy') ORDER BY 1";

    [Test]
    [Arguments("legacy", "member", "owner_id")]
    [Arguments("app", "tb_members", "owner_id")]
    [Arguments("app", "member", "owned_by")]
    public async Task A_new_name_is_held_back_until_destructive_changes_are_allowed(
        string schema,
        string table,
        string column
    )
    {
        await using var database = await MigratedDatabase.CreateAsync();
        database.Capture(Members("app", "member", "owner_id"));
        await database.ApplyAsync();
        var before = await database.QueryAsync(Columns);

        var changed = database.Capture(Members(schema, table, column));
        var blocked = await database.ApplyAsync();
        var held = await database.QueryAsync(Columns);
        var allowed = await database.ApplyAsync(allowDestructive: true);

        await Assert.That(changed.Migration!.IsDestructive).IsTrue();
        await Assert.That(blocked.BlockedDestructive).IsTrue();
        await Assert.That(held).IsEquivalentTo(before);
        await Assert.That(allowed.Refusal).IsNull();

        await Assert
            .That(await database.QueryAsync(Columns))
            .IsEquivalentTo([$"{schema}.{table}.id", $"{schema}.{table}.{column}"]);
    }

    private static SchemaSnapshot Members(string schema, string table, string column) =>
        new(
            1,
            [schema],
            [
                new TableSnapshot(
                    schema,
                    table,
                    [
                        new ColumnSnapshot("id", "Int", true, true, null),
                        new ColumnSnapshot(column, "Int", false, false, null),
                    ],
                    []
                ),
            ]
        );
}
