using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 031, piece G: each migration written by hand for a project of the repository applies, and the database is then that
/// of its schema.
/// </summary>
public sealed class RepositoryMigrationConformanceTests
{
    public static IEnumerable<string> Projects() => RepositorySchemas.Projects;

    [Test]
    [MethodDataSource(nameof(Projects))]
    public async Task A_migration_by_hand_gives_the_database_of_its_schema(string project)
    {
        var text = await File.ReadAllTextAsync(
            Path.Combine(
                RepositorySchemas.Root,
                "tests/Goodb.Language.Tests/Replay/Schemas",
                $"{Path.GetFileName(project)}.goml"
            )
        );

        var directory = LanguageMigrations.Directory(text);
        await using var database = await AppliedDatabase.CreateAsync();

        var applier = new MigrationApplier(
            PostgreSqlMigrationDatabase.Instance,
            database.DataSource,
            "1"
        );

        var report = await applier.ApplyAsync(directory, allowDestructive: true);

        await Assert.That(report.Refusal?.Message ?? string.Empty).IsEqualTo(string.Empty);

        var final = directory.InFileOrder.Replay.Final;
        await using var created = await CreatedAsync(final);

        await Assert
            .That(await DifferenceAsync(created, final, database.ConnectionString))
            .IsEqualTo(string.Empty);
    }
}
