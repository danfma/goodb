using Goodb.Abstractions.Migrations;
using Goodb.Migrations;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Stash;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A collection of values is a column to <c>migration create</c>, <c>apply</c> and <c>baseline</c> (037).</summary>
public sealed class ValueCollectionMigrationConformanceTests
{
    private static readonly string[] Added = ["tags", "image_urls", "titles"];

    [Test]
    public async Task A_migrated_schema_serves_the_statements_of_the_collections()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");
        using var directory = new Directory();
        MigrationRunner.Create(Stash(), directory.Path, "init");

        await Apply(harness, directory);

        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddShelf(1);
        await session.AddCrate(1, 1);
        await session.TagCrate(1, "b");
        await session.TitleCrate(1, "en", "Crate");

        var crate = (await session.Crate(1).ToListAsync()).Single();

        await Assert.That(crate.Tags.Single()).IsEqualTo("b");
        await Assert.That(crate.Titles["en"]).IsEqualTo("Crate");
        await Assert.That(crate.Images.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Collections_added_to_a_table_with_rows_are_empty_in_them()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");
        using var directory = new Directory();
        MigrationRunner.Create(Without(Stash(), Added), directory.Path, "init");
        await Apply(harness, directory);
        await harness.ExecuteAsync("INSERT INTO stash.shelf (id) VALUES (1)");
        await harness.ExecuteAsync(
            "INSERT INTO stash.crate (id, shelf_id, marks, flags, letters, bytes, shorts, longs, amounts, ids, instants, "
                + "clocks, days, times, prices, log) VALUES (1, 1, '{}', '{}', '{}', '{}', '{}', '{}', '{}', '{}', '{}', "
                + "'{}', '{}', '{}', '{}', '{}')"
        );

        var created = MigrationRunner.Create(Stash(), directory.Path, "collections");
        await Apply(harness, directory);

        await Assert.That(created.Unsupported.Count).IsEqualTo(0);
        await Assert
            .That(
                await harness.RowsAsync(
                    "SELECT cardinality(tags), cardinality(image_urls), titles::text FROM stash.crate"
                )
            )
            .IsEquivalentTo(await harness.RowsAsync("SELECT 0, 0, '{}'::text"));
    }

    [Test]
    public async Task A_database_that_has_the_columns_takes_the_first_migration_as_applied()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        using var directory = new Directory();
        MigrationRunner.Create(Stash(), directory.Path, "init");

        await using var dataSource = GoodbPostgres.CreateDataSource(harness.ConnectionString);
        var result = await MigrationRunner.BaselineAsync(dataSource, directory.Path);

        await Assert.That(result.Refusal).IsNull();
        await Assert.That(result.ConstraintsNotFound.Count).IsEqualTo(0);
    }

    // A member that becomes a collection is not a change that the tool makes by itself.
    [Test]
    public async Task A_column_of_one_value_that_becomes_a_collection_is_not_migrated_alone()
    {
        using var directory = new Directory();
        var stash = Stash();
        MigrationRunner.Create(Retyped(stash, "tags", "String"), directory.Path, "init");

        var created = MigrationRunner.Create(stash, directory.Path, "collect");

        await Assert.That(created.Unsupported.Count).IsEqualTo(1);
    }

    private static async Task Apply(ProviderHarness harness, Directory directory)
    {
        await using var dataSource = GoodbPostgres.CreateDataSource(harness.ConnectionString);
        var result = await MigrationRunner.ApplyAsync(dataSource, directory.Path);

        await Assert.That(result.Refusal).IsNull();
    }

    private static SchemaSnapshot Stash()
    {
        var all = SchemaSnapshotRegistry.Current!;

        return all with
        {
            Schemas = ["stash"],
            Tables = [.. all.Tables.Where(x => x.Schema == "stash")],
        };
    }

    private static SchemaSnapshot Without(SchemaSnapshot snapshot, string[] columns) =>
        snapshot with
        {
            Tables =
            [
                .. snapshot.Tables.Select(table =>
                    table.Name == "crate"
                        ? table with
                        {
                            Columns = [.. table.Columns.Where(x => !columns.Contains(x.Name))],
                        }
                        : table
                ),
            ],
        };

    private static SchemaSnapshot Retyped(SchemaSnapshot snapshot, string column, string type) =>
        snapshot with
        {
            Tables =
            [
                .. snapshot.Tables.Select(table =>
                    table.Name == "crate"
                        ? table with
                        {
                            Columns =
                            [
                                .. table.Columns.Select(x =>
                                    x.Name == column ? x with { DslType = type, Default = null } : x
                                ),
                            ],
                        }
                        : table
                ),
            ],
        };

    private sealed class Directory : IDisposable
    {
        public string Path { get; } =
            System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "goodb_coll_" + Guid.NewGuid().ToString("N")
            );

        public void Dispose()
        {
            if (System.IO.Directory.Exists(Path))
            {
                System.IO.Directory.Delete(Path, recursive: true);
            }
        }
    }
}
