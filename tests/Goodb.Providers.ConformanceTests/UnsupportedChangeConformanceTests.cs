using Goodb.Abstractions.Migrations;
using Goodb.Migrations;
using Goodb.Provider.PostgreSql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A change no migration can express is drift, also when it is the only change. What <c>create</c> says of it is
/// tested on the tool itself.
/// </summary>
public sealed class UnsupportedChangeConformanceTests
{
    [Test]
    public async Task Status_reports_it_as_drift()
    {
        await using var database = await MigratedDatabase.CreateAsync();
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
