using Goodb.Abstractions.Migrations;
using Goodb.Migrations;
using Goodb.Provider.PostgreSql;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 014: the token that stops an apply is not the one that rolls its migration back, so what the caller gets is
/// what stopped the migration, as the database told it.
/// </summary>
public sealed class CancelledApplyConformanceTests
{
    private const string WaitingForTheHistory =
        "SELECT count(*)::text FROM pg_locks WHERE NOT granted AND relation = 'goodb_migration_history'::regclass";

    [Test]
    public async Task Cancelled_apply_reports_what_the_database_cancelled_and_changes_nothing()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        var schema = Member();
        database.Capture(schema);
        await using var dataSource = GoodbPostgres.CreateDataSource(database.ConnectionString);

        // A status leaves an empty history behind, which the lock then holds against the record of the migration.
        await MigrationRunner.StatusAsync(dataSource, database.MigrationsDirectory, schema);
        await using var holder = await dataSource.OpenAsync();
        await holder.BeginAsync();
        await holder.ExecuteAsync(new("LOCK TABLE goodb_migration_history IN EXCLUSIVE MODE"));

        using var cancellation = new CancellationTokenSource();

        var applying = Task.Run(async () =>
            await MigrationRunner.ApplyAsync(
                dataSource,
                database.MigrationsDirectory,
                ct: cancellation.Token
            )
        );

        await WaitUntilAsync(database, WaitingForTheHistory);
        await cancellation.CancelAsync();

        var failure = await Assert
            .That(async () => await applying)
            .Throws<OperationCanceledException>();

        await Assert.That(failure!.InnerException).IsTypeOf<PostgresException>();

        await holder.RollbackAsync();

        await Assert
            .That(await database.QueryAsync("SELECT coalesce(to_regclass('app.member')::text, '')"))
            .IsEquivalentTo([""]);

        await Assert.That((await database.ApplyAsync()).Applied).IsEquivalentTo(["0001"]);
    }

    private static SchemaSnapshot Member() =>
        new(
            1,
            ["app"],
            [
                new TableSnapshot(
                    "app",
                    "member",
                    [new ColumnSnapshot("id", "Int", false, false, null)],
                    []
                ),
            ]
        );

    private static async Task WaitUntilAsync(MigratedDatabase database, string waiting)
    {
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        while ((await database.QueryAsync(waiting))[0] == "0")
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), patience.Token);
        }
    }
}
