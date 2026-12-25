using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Migrations;
using Goodb.Provider.PostgreSql;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 027: a baseline and an apply that start together over a database that has its table. Whichever takes the
/// schema lock first does its work, and the other says what it then finds. Each test holds a lock of its own until both
/// wait, so that the order is the one it says.
/// </summary>
public sealed class BaselineBesideApplyTests
{
    private const string Existing = "CREATE SCHEMA app; CREATE TABLE app.member (id integer);";

    // Stops whoever records a migration, which by then holds the schema lock.
    private const string HoldTheHistory =
        "LOCK TABLE goodb_migration_history IN EXCLUSIVE MODE";

    private const string WaitingForTheHistory =
        "SELECT count(*) FROM pg_locks WHERE NOT granted AND relation = 'goodb_migration_history'::regclass";

    private const string WaitingForTheSchema =
        "SELECT count(*) FROM pg_locks WHERE NOT granted AND locktype = 'advisory' "
        + "AND database = (SELECT oid FROM pg_database WHERE datname = current_database())";

    private const string Recorded = "SELECT id FROM goodb_migration_history ORDER BY id";

    [Test]
    public async Task A_baseline_that_is_first_records_and_the_apply_has_nothing_to_run()
    {
        await using var database = await MigratedDatabase.StartAsync();
        await using var race = await Race.StartAsync(database);
        await race.HoldAsync(HoldTheHistory);

        var baseline = race.Baseline();
        await race.WaitForAsync(WaitingForTheHistory, 1);
        var apply = race.Apply();
        await race.WaitForAsync(WaitingForTheSchema, 1);
        await race.ReleaseAsync();

        await Assert.That((await baseline).Recorded).IsEqualTo("0001");
        await Assert.That((await apply).Refusal).IsNull();
        await Assert.That((await apply).Applied).IsEmpty();
        await Assert.That(await database.QueryAsync(Recorded)).IsEquivalentTo(["0001"]);
    }

    [Test]
    public async Task An_apply_that_is_first_runs_and_the_baseline_is_refused()
    {
        await using var database = await MigratedDatabase.StartAsync();
        await using var race = await Race.StartAsync(database);
        await race.HoldAsync(HoldTheHistory);

        var apply = race.Apply();
        await race.WaitForAsync(WaitingForTheHistory, 1);
        var baseline = race.Baseline();
        await race.WaitForAsync(WaitingForTheSchema, 1);
        await race.ReleaseAsync();

        await Assert.That((await apply).Applied).IsEquivalentTo(["0001"]);
        await Assert.That((await baseline).Recorded).IsNull();
        await Assert.That((await baseline).Refusal).Contains("history already has migration 0001");
        await Assert.That(await database.QueryAsync(Recorded)).IsEquivalentTo(["0001"]);
    }

    // The apply has read an empty history when the baseline records the first migration, which it then leaves out.
    [Test]
    public async Task A_baseline_between_the_reading_and_the_running_of_an_apply_leaves_it_the_rest()
    {
        await using var database = await MigratedDatabase.StartAsync();
        await using var race = await Race.StartAsync(database);
        database.Capture(Members("id", "code"));
        await race.HoldSchemaAsync();

        var apply = race.Apply();
        await race.WaitForAsync(WaitingForTheSchema, 1);
        var baseline = race.Baseline();
        await race.WaitForAsync(WaitingForTheSchema, 2);
        await race.ReleaseAsync();

        await Assert.That((await baseline).Recorded).IsEqualTo("0001");
        await Assert.That((await apply).Refusal).IsNull();
        await Assert.That((await apply).Applied).IsEquivalentTo(["0002"]);
        await Assert.That(await database.QueryAsync(Recorded)).IsEquivalentTo(["0001", "0002"]);
    }

    private static SchemaSnapshot Members(params string[] columns) =>
        new(
            1,
            ["app"],
            [
                new TableSnapshot(
                    "app",
                    "member",
                    [.. columns.Select(x => new ColumnSnapshot(x, "Int", false, false, null))],
                    []
                ),
            ]
        );

    // The database, its first migration, and the session that holds the two back.
    private sealed class Race : IAsyncDisposable
    {
        private readonly MigratedDatabase _database;
        private readonly IDataSource _dataSource;
        private readonly IDbSession _holder;

        private Race(MigratedDatabase database, IDataSource dataSource, IDbSession holder)
        {
            _database = database;
            _dataSource = dataSource;
            _holder = holder;
        }

        public static async Task<Race> StartAsync(MigratedDatabase database)
        {
            database.Capture(Members("id"));

            await using (var connection = new NpgsqlConnection(database.ConnectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = Existing;
                await command.ExecuteNonQueryAsync();
            }

            var dataSource = GoodbPostgres.CreateDataSource(database.ConnectionString);

            // A status leaves an empty history behind.
            await MigrationRunner.StatusAsync(
                dataSource,
                database.MigrationsDirectory,
                Members("id")
            );

            return new Race(database, dataSource, await dataSource.OpenAsync());
        }

        public async Task HoldAsync(string sql)
        {
            await _holder.BeginAsync();
            await _holder.ExecuteAsync(new(sql));
        }

        public async Task HoldSchemaAsync()
        {
            await _holder.BeginAsync();
            await _holder.LockSchemaAsync();
        }

        public async Task ReleaseAsync() => await _holder.CommitAsync();

        public Task<BaselineResult> Baseline() =>
            Task.Run(async () =>
                await MigrationRunner.BaselineAsync(_dataSource, _database.MigrationsDirectory)
            );

        public Task<ApplyResult> Apply() => Task.Run(() => _database.ApplyAsync());

        public async Task WaitForAsync(string waiting, int count)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var connection = new NpgsqlConnection(_database.ConnectionString);
            await connection.OpenAsync(timeout.Token);
            await using var command = connection.CreateCommand();
            command.CommandText = waiting;

            while ((long)(await command.ExecuteScalarAsync(timeout.Token))! < count)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50), timeout.Token);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _holder.DisposeAsync();
            await _dataSource.DisposeAsync();
        }
    }
}
