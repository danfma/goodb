using Goodb.Abstractions.Migrations;

namespace Goodb.Migrations.Tests;

/// <summary>
/// The artifacts of <see cref="MigrationRunner"/> hold no policy and no session default (041): a schema that has one is
/// refused, since its tables would be made without them.
/// </summary>
public class SessionSchemaRefusalTests
{
    private static SchemaSnapshot Schema(bool readsSession) =>
        new(
            1,
            ["app"],
            [
                new TableSnapshot(
                    "app",
                    "note",
                    [
                        new ColumnSnapshot(
                            "id",
                            "Int",
                            NotNull: true,
                            PrimaryKey: true,
                            Default: null
                        ),
                    ],
                    []
                )
                {
                    ReadsSession = readsSession,
                },
            ]
        );

    [Test]
    public async Task Create_writes_nothing_for_a_schema_with_a_policy()
    {
        using var directory = new Authoring.TemporaryDirectory();

        var refused = MigrationRunner.Create(
            Schema(readsSession: true),
            directory.Migrations,
            "create"
        );

        var written = MigrationRunner.Create(
            Schema(readsSession: false),
            directory.Migrations,
            "create"
        );

        await Assert.That(refused.Created).IsFalse();
        await Assert.That(refused.Refusal).Contains("\"app\".\"note\"");
        await Assert.That(written.Created).IsTrue();
    }

    [Test]
    public async Task A_table_that_gains_a_policy_is_not_taken_as_unchanged()
    {
        using var directory = new Authoring.TemporaryDirectory();
        MigrationRunner.Create(Schema(readsSession: false), directory.Migrations, "create");

        var refused = MigrationRunner.Create(
            Schema(readsSession: true),
            directory.Migrations,
            "isolate"
        );

        await Assert.That(refused.Refusal).IsNotNull();
    }
}
