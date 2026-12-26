using System.Data.Common;
using System.Globalization;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Changes;
using Goodb.Provider.PostgreSql;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.AppliedDatabase;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 031: whatever runs the migrations, a role and a search path of any kind, <c>apply</c> and <c>script</c> mixed, broken
/// off at any place and started twice at once, what the history says ran is what ran, once.
/// </summary>
/// <remarks>
/// Each migration writes down that it ran, and whether it was recorded before it did. A run is made of a seed, so that a
/// failure names what to run again; where it is broken off also depends on the machine.
/// </remarks>
public sealed class RandomMigrationRunConformanceTests
{
    private const string Ledger = "public.ran";

    private const int Actions = 8;

    private const string Runner = "runner";

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    [Arguments(4)]
    [Arguments(5)]
    [Arguments(6)]
    [Arguments(7)]
    [Arguments(8)]
    [Arguments(9)]
    [Arguments(10)]
    [Arguments(11)]
    [Arguments(12)]
    public async Task What_the_history_says_ran_is_what_ran_once(int seed)
    {
        await using var run = await Run.OfAsync(seed);

        for (var i = 0; i < Actions; i++)
        {
            await run.ActAsync();
            await run.CheckAsync();
        }

        await run.FinishAsync();
    }

    /// <summary>One database, its migrations and what has happened to it.</summary>
    private sealed class Run : IAsyncDisposable
    {
        private readonly AppliedDatabase _database;
        private readonly Random _random;
        private readonly MigrationSequence _sequence;
        private readonly string _role;
        private readonly string _connectionString;
        private readonly int _seed;
        private readonly List<string> _log = [];
        private int _breaks;

        private Run(
            AppliedDatabase database,
            Random random,
            MigrationSequence sequence,
            string role,
            string connectionString,
            int seed
        )
        {
            _database = database;
            _random = random;
            _sequence = sequence;
            _role = role;
            _connectionString = connectionString;
            _seed = seed;
        }

        public static async Task<Run> OfAsync(int seed)
        {
            var random = new Random(seed);
            var database = await CreateAsync();
            var role = $"role_{Guid.NewGuid():N}";
            var connection = new NpgsqlConnectionStringBuilder(database.ConnectionString);

            await database.ExecuteAsync(
                $"CREATE ROLE {role} LOGIN PASSWORD 'secret'; "
                    + $"GRANT CREATE ON DATABASE {connection.Database} TO {role}; "
                    + $"CREATE TABLE {Ledger} (n int, was_recorded boolean); "
                    + $"GRANT SELECT, INSERT ON {Ledger} TO {role}; "
                    + "CREATE SCHEMA on_path"
            );

            // A role named as the schema that the first migration creates, or a path whose first schema is renamed.
            var isRole = random.Next(2) == 0;

            if (isRole)
            {
                connection.Username = role;
                connection.Password = "secret";
            }
            else
            {
                connection.SearchPath = "on_path,public";
            }

            // What is terminated is one of these, and no connection of the test.
            connection.ApplicationName = Runner;
            connection.Pooling = false;

            var length = random.Next(4, 8);

            var migrations = Enumerable
                .Range(1, length)
                .Select(x => MigrationOf(x, random, role, renames: !isRole))
                .ToList();

            return new Run(
                database,
                random,
                MigrationSequence.Of(migrations),
                isRole ? role : "postgres",
                connection.ConnectionString,
                seed
            );
        }

        public async Task ActAsync()
        {
            var isTwice = _random.Next(4) == 0;
            var first = Starting();

            if (isTwice)
            {
                var second = Starting();
                await Task.WhenAll(first, second);
            }
            else
            {
                await first;
            }
        }

        // What holds after anything that happened.
        public async Task CheckAsync()
        {
            var recorded = await RecordedNamesAsync();
            var expected = _sequence.Migrations.Take(recorded.Count).Select(x => x.File.Name.Value);
            await Assert
                .That(string.Join(' ', recorded))
                .IsEqualTo(string.Join(' ', expected))
                .Because(Story());

            var ran = await _database.RowsAsync($"SELECT n, was_recorded FROM {Ledger}");

            foreach (var migration in _sequence.Migrations)
            {
                var number = migration.File.Number.ToString(CultureInfo.InvariantCulture);
                var times = ran.Count(x => x.Split('|')[0] == number);
                var isRecorded = recorded.Contains(migration.File.Name.Value);

                await Assert
                    .That(ran.Contains($"{number}|True") && !migration.RunsInTransaction)
                    .IsFalse()
                    .Because($"{migration.File.Label} ran after it was recorded. {Story()}");

                if (migration.RunsInTransaction)
                {
                    await Assert
                        .That(times)
                        .IsEqualTo(isRecorded ? 1 : 0)
                        .Because($"{migration.File.Label}. {Story()}");
                }
                else
                {
                    // Without a transaction what ran of a run that was broken off runs again.
                    await Assert
                        .That(times >= (isRecorded ? 1 : 0) && times <= 1 + _breaks)
                        .IsTrue()
                        .Because($"{migration.File.Label} ran {times} times. {Story()}");
                }
            }
        }

        // Left alone, apply brings the database to the end.
        public async Task FinishAsync()
        {
            for (var i = 0; i < _sequence.Migrations.Count; i++)
            {
                await ApplyAsync(CancellationToken.None);
            }

            await CheckAsync();

            await Assert
                .That((await RecordedNamesAsync()).Count)
                .IsEqualTo(_sequence.Migrations.Count)
                .Because(Story());
        }

        public ValueTask DisposeAsync() => _database.DisposeAsync();

        private void Log(string line)
        {
            lock (_log)
            {
                _log.Add(line);
            }
        }

        private static PreparedMigration MigrationOf(
            int number,
            Random random,
            string role,
            bool renames
        )
        {
            var name = $"step_{number}";

            var ran = Sql(
                $"INSERT INTO {Ledger} SELECT {number}, EXISTS (SELECT 1 FROM pg_catalog.pg_class "
                    + "WHERE relname = 'migration_history') AND "
                    + $"(xpath('//c/text()', query_to_xml('SELECT count(*) AS c FROM goodb.migration_history "
                    + $"WHERE name = ''{name}''', false, true, '')))[1]::text::int > 0 "
                    + "FROM pg_catalog.pg_sleep(0.15)"
            );

            if (number == 1)
            {
                return Migration(number, name, new CreateSchema(role), ran);
            }

            if (renames && number == 2)
            {
                return Migration(number, name, ran, new RenameSchema("on_path", "moved"));
            }

            if (random.Next(3) == 0)
            {
                return Prepared(number, name, name, withoutTransaction: true, ran);
            }

            string[] leftovers =
            [
                "SET search_path TO pg_catalog",
                "SET default_transaction_read_only = on",
                "CREATE TEMPORARY TABLE ran (n int, was_recorded boolean)",
                "SELECT pg_advisory_unlock_all()",
                "SELECT pg_sleep(0.1)",
            ];

            var leftover = Sql(leftovers[random.Next(leftovers.Length)]);

            return Migration(number, name, ran, leftover);
        }

        // Apply or a script, perhaps broken off: cancelled, or its connection closed by the server. All that is drawn
        // is drawn before the first wait, so that two that start at once do not draw at once.
        private async Task Starting()
        {
            var isScript = _random.Next(3) == 0;
            var breaking = _random.Next(3);
            var delay = _random.Next(isScript ? 1200 : 800);
            var howFar = _random.NextDouble();
            var mayStop = _random.Next(2) == 0;
            var which = _random.Next(2);

            if (isScript)
            {
                var recorded = (await RecordedNamesAsync()).Count;
                // Half of the time the next one; else any of those before, which are recorded.
                var from = howFar < 0.5 ? recorded + 1 : 1 + (int)((howFar - 0.5) * 2 * recorded);

                // Without stopping at an error, what follows one without a transaction runs, as the script says.
                var stops = _sequence.Migrations.Any(x => !x.RunsInTransaction) || mayStop;

                var breaks = breaking == 0 ? TerminateAsync(delay, which) : Task.CompletedTask;
                Log($"script from {from}, stops {stops}, terminated {breaking == 0} at {delay}");
                await ScriptAsync(from, stops);
                await breaks;

                return;
            }

            using var cancellation = new CancellationTokenSource();

            if (breaking == 0)
            {
                Interlocked.Increment(ref _breaks);
                cancellation.CancelAfter(delay);
            }

            var terminating = breaking == 1 ? TerminateAsync(delay, which) : Task.CompletedTask;
            Log($"apply, cancelled {breaking == 0}, terminated {breaking == 1} at {delay}");
            await ApplyAsync(cancellation.Token);
            await terminating;
        }

        private async Task ApplyAsync(CancellationToken cancellationToken)
        {
            await using var dataSource = GoodbPostgres.CreateDataSource(_connectionString);

            try
            {
                var report = await new MigrationApplier(
                    PostgreSqlMigrationDatabase.Instance,
                    dataSource,
                    ToolVersion
                ).ApplyAsync(
                    HandMadeMigrations.Of(_sequence),
                    cancellationToken: cancellationToken
                );

                Log(
                    $"applied [{string.Join(' ', report.Applied)}] {report.Refusal?.Message.ReplaceLineEndings(" ")}"
                );
            }
            catch (Exception exception)
                when (exception is DbException or OperationCanceledException)
            {
                Log($"apply ended with {exception.GetType().Name}");
            }
        }

        private async Task ScriptAsync(int from, bool stops)
        {
            var script = MigrationScript
                .Write(PostgreSqlMigrationDatabase.Instance, _sequence, ToolVersion, from)
                .Script!;

            // A role of its own connects with its path; the other path is given in the script, as PGOPTIONS would.
            var text =
                _role == "postgres" ? "SET search_path = on_path, public;\n" + script : script;

            try
            {
                var errors = await _database.RunWithPsqlAsync(
                    text,
                    _role == "postgres" ? null : _role,
                    stops
                );

                Log($"psql: {errors.ReplaceLineEndings(" ")}");
            }
            catch (InvalidOperationException exception)
            {
                // psql ends so when the server closes its connection.
                Log($"psql: {exception.Message.ReplaceLineEndings(" ")}");
            }
        }

        // One of the connections of the database that are running something, when there is one.
        private async Task TerminateAsync(int delay, int which)
        {
            Interlocked.Increment(ref _breaks);
            await Task.Delay(delay);

            await _database.ExecuteAsync(
                "SELECT pg_terminate_backend(pid) FROM pg_stat_activity "
                    + "WHERE datname = current_database() "
                    + $"AND application_name IN ('{Runner}', 'psql') "
                    + $"ORDER BY pid OFFSET {which} LIMIT 1"
            );
        }

        private async Task<List<string>> RecordedNamesAsync()
        {
            var isThere = await _database.RowsAsync(
                "SELECT to_regclass('goodb.migration_history') IS NOT NULL"
            );

            return isThere[0] == "True"
                ? await _database.RowsAsync(
                    "SELECT name FROM goodb.migration_history ORDER BY position"
                )
                : [];
        }

        private string Story() =>
            $"Seed {_seed}, as {_role}, over "
            + string.Join(
                ' ',
                _sequence.Migrations.Select(x => x.RunsInTransaction ? "tx" : "no-tx")
            )
            + ":\n"
            + string.Join('\n', _log);
    }
}
