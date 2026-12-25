using Goodb.Abstractions.Migrations;
using Goodb.Migrations;
using Goodb.Provider.PostgreSql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 028: the artifacts were written by the version before annotations, from the earlier form of these schemas.
/// The converted schema is the same schema, so a database migrated then is up to date.
/// </summary>
public sealed class AnnotationMigrationConformanceTests
{
    [Test]
    [Arguments("press")]
    [Arguments("typed")]
    [Arguments("guards")]
    [Arguments("contacts")]
    public async Task A_migration_made_before_annotations_leaves_the_converted_schema_up_to_date(
        string module
    )
    {
        await using var migrated = await MigratedDatabase.CreateAsync();
        CopyArtifacts(module, migrated.MigrationsDirectory);
        var schema = WithoutTheVersionOfGuards(SnapshotOf(module));

        await migrated.ApplyAsync();

        await using var dataSource = GoodbPostgres.CreateDataSource(migrated.ConnectionString);
        var status = await MigrationRunner.StatusAsync(
            dataSource,
            migrated.MigrationsDirectory,
            schema
        );

        await Assert.That(status.State).IsEqualTo(MigrationState.UpToDate);
        await Assert.That(status.Applied.Count).IsEqualTo(1);
        await Assert.That(migrated.Capture(schema).Created).IsFalse();
    }

    // '@concurrency' no longer takes a 'Char' (029), and the artifact has the default that it gave the column.
    private static SchemaSnapshot WithoutTheVersionOfGuards(SchemaSnapshot schema) =>
        schema with
        {
            Tables =
            [
                .. schema.Tables.Select(x =>
                    x with
                    {
                        Columns =
                        [
                            .. x.Columns.Select(c =>
                                x.Name == "guarded" && c.Name == "version"
                                    ? c with
                                    {
                                        Default = "0",
                                    }
                                    : c
                            ),
                        ],
                    }
                ),
            ],
        };

    private static SchemaSnapshot SnapshotOf(string module)
    {
        var all = SchemaSnapshotRegistry.Current!;

        return new SchemaSnapshot(
            all.SchemaVersion,
            [module],
            [.. all.Tables.Where(x => x.Schema == module)]
        );
    }

    private static void CopyArtifacts(string module, string directory)
    {
        var source = Path.Combine(
            AppContext.BaseDirectory,
            "Artifacts",
            "BeforeAnnotations",
            module
        );
        Directory.CreateDirectory(directory);

        foreach (var file in Directory.GetFiles(source, "*.json"))
        {
            File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
        }
    }
}
