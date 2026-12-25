using Goodb.Abstractions.Migrations;
using Goodb.Migrations;
using Goodb.Provider.PostgreSql;
using Goodb.Tool;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A change no migration can express is reported, also when it is the only change.</summary>
public sealed class UnsupportedChangeConformanceTests
{
    [Test]
    public async Task Status_reports_it_as_drift()
    {
        await using var database = await MigratedDatabase.StartAsync();
        database.Capture(Members("Int"));
        await database.ApplyAsync();
        await using var dataSource = GoodbPostgres.CreateDataSource(database.ConnectionString);

        var status = await MigrationRunner.StatusAsync(
            dataSource,
            database.MigrationsDirectory,
            Members("Long")
        );

        await Assert.That(status.State).IsEqualTo(MigrationState.Drift);
        await Assert.That(status.Detail).Contains("member.code");
    }

    [Test]
    public async Task Create_says_what_it_could_not_write()
    {
        await using var database = await MigratedDatabase.StartAsync();
        database.Capture(Members("Int"));

        var report = MigrationCommands.Report(database.Capture(Members("Long")));

        await Assert.That(string.Join("\n", report)).Contains("member.code");
        await Assert.That(report).DoesNotContain("No schema changes.");
    }

    private static SchemaSnapshot Members(string codeType) =>
        new(
            1,
            ["app"],
            [
                new TableSnapshot(
                    "app",
                    "member",
                    [new ColumnSnapshot("code", codeType, true, false, null)],
                    []
                ),
            ]
        );
}
