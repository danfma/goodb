using System.Collections.Concurrent;
using System.Data.Common;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.CommandCalls;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>The call of a function that gives nothing, as a command of a mutation (110).</summary>
public sealed class FunctionWithoutResultConformanceTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static readonly string[] PostgresFunctions =
    [
        "CREATE TABLE goodb_notes (position serial, body text NOT NULL)",
        "CREATE FUNCTION goodb_note(body text) RETURNS void LANGUAGE sql AS 'INSERT INTO goodb_notes (body) VALUES (body)'",
        "CREATE FUNCTION goodb_note_key(key integer) RETURNS void LANGUAGE sql AS 'INSERT INTO goodb_notes (body) VALUES (key::text)'",
        "CREATE FUNCTION goodb_note_time(moment timestamptz) RETURNS void LANGUAGE sql AS 'INSERT INTO goodb_notes (body) VALUES ((moment IS NOT NULL)::text)'",
        "CREATE FUNCTION goodb_answer(body text) RETURNS SETOF integer LANGUAGE sql AS 'INSERT INTO goodb_notes (body) VALUES (body); SELECT generate_series(1, 3)'",
        "CREATE FUNCTION goodb_refuse(body text) RETURNS void LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION '%', body; END $$",
    ];

    public enum Around
    {
        Block,
        Session,
        CallersTransaction,
    }

    // The second waits for the lock before it reads the row, so it sees what the first wrote.
    [Test]
    [Arguments(Around.Block)]
    [Arguments(Around.Session)]
    [Arguments(Around.CallersTransaction)]
    public async Task What_follows_the_lock_waits_for_who_holds_it(Around around)
    {
        await using var database = await CallDatabase.CreateAsync("postgres");
        await using var first = await database.Factory.OpenSessionAsync();
        await first.OpenAccount(1, 100);

        await using var held = await first.BeginTransactionAsync();
        await Assert.That(await first.ChargeInTransaction(1, 10)).IsEqualTo(1);

        var second = Task.Run(() => ChargedAsync(database, around, 95));

        await WaitForTheLockAsync(database.Harness, second);
        await held.CommitAsync();

        await Assert.That(await second.WaitAsync(Patience)).IsEqualTo(0);
        await Assert.That(await BalancesAsync(first)).IsEquivalentTo(["1 90"]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_mutation_gives_with_calls_what_it_gives_without(string provider)
    {
        await using var database = await CallDatabase.CreateAsync(provider);
        await using var session = await database.Factory.OpenSessionAsync();
        await session.OpenAccount(1, 10);
        await session.OpenAccount(2, 10);

        var alone = await session.ChangedAlone(1, 5);
        var among = await session.ChangedAmongCalls(2, 5);

        await Assert.That(among).IsEqualTo(alone).And.IsEqualTo(1);
        await Assert.That(await BalancesAsync(session)).IsEquivalentTo(["1 30", "2 30"]);
        await Assert.That(await session.ReturnedAmongCalls(2)).IsEqualTo(30);
        await Assert.That(await session.ReturnedAmongCalls(2)).IsNull();

        await Assert
            .That(await database.NotesAsync())
            .IsEquivalentTo(["before", "between", "after", "before", "after", "before", "after"]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_mutation_of_calls_alone_runs_each_once(string provider)
    {
        await using var database = await CallDatabase.CreateAsync(provider);
        await using var session = await database.Factory.OpenSessionAsync();

        await session.NoteTwice("a");
        await session.NoteOnce("b");

        await Assert.That(await database.NotesAsync()).IsEquivalentTo(["a", "a", "b"]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_call_takes_the_key_that_the_database_generated(string provider)
    {
        await using var database = await CallDatabase.CreateAsync(provider);
        await using var session = await database.Factory.OpenSessionAsync();

        await session.AddNoted("x");

        var entry = (await session.Entries().ToListAsync()).Single();
        await Assert.That(await database.NotesAsync()).IsEquivalentTo([$"{entry.Id}"]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_call_takes_what_a_block_gave_that_ended_in_a_call(string provider)
    {
        await using var database = await CallDatabase.CreateAsync(provider);
        await using var session = await database.Factory.OpenSessionAsync();
        await session.OpenAccount(1, 42);

        await session.NoteOfBlock(1);

        await Assert.That(await database.NotesAsync()).IsEquivalentTo(["inside", "42"]);
        await Assert.That(await BalancesAsync(session)).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_call_takes_a_value_of_the_session_and_the_time(string provider)
    {
        await using var database = await CallDatabase.CreateAsync(provider);

        await using var session = await database.Factory.OpenSessionAsync(
            new CommandCallsSessionValues { Clerk = "ada" }
        );

        await session.NoteWhoAndWhen();

        await Assert.That(await database.NotesAsync()).IsEquivalentTo(["ada", "true"]);
    }

    // The driver counts -1 rows for it.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task No_count_of_a_call_is_below_zero(string provider)
    {
        var log = new RecordedLog();
        await using var database = await CallDatabase.CreateAsync(provider, log);
        await using var session = await database.Factory.OpenSessionAsync();

        await session.NoteOnce("a");
        await session.NoteTwice("b");
        await session.ChangedAmongCalls(1, 1);

        var counts = log.Entries.Where(x => x.Properties.ContainsKey("Rows")).Select(x => x.Rows);
        await Assert.That(log.Entries).IsNotEmpty();
        await Assert.That(counts.Where(x => x < 0)).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_a_function_raises_leaves_nothing_of_the_block(string provider)
    {
        await using var database = await CallDatabase.CreateAsync(provider);
        await using var session = await database.Factory.OpenSessionAsync();

        var error = await Assert
            .That(async () => await session.Refused(1, "closed"))
            .Throws<DbException>();

        await Assert.That(error!.Message).Contains("closed");
        await Assert.That(await BalancesAsync(session)).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_a_function_raises_forbids_the_commit(string provider)
    {
        await using var database = await CallDatabase.CreateAsync(provider);
        await using var session = await database.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.OpenAccount(1, 1);

            await Assert.That(async () => await session.Refused(2, "closed")).Throws<DbException>();

            await Assert
                .That(async () => await transaction.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        await Assert.That(await BalancesAsync(session)).IsEmpty();
    }

    [Test]
    public async Task A_database_without_a_name_refuses_it_before_anything_is_sent()
    {
        await using var database = await CallDatabase.CreateAsync("sqlite");
        await using var session = await database.Factory.OpenSessionAsync();

        await Assert
            .That(async () => await session.AskPostgresOnly(1, "x"))
            .Throws<NotSupportedException>();

        await Assert.That(await BalancesAsync(session)).IsEmpty();
    }

    [Test]
    public async Task A_lock_of_a_transaction_without_one_is_refused_before_anything_is_sent()
    {
        var log = new RecordedLog();
        await using var database = await CallDatabase.CreateAsync("postgres", log);
        await using var session = await database.Factory.OpenSessionAsync();

        Func<Task>[] calls =
        [
            async () => await session.OnlyLock(1),
            async () => await session.OnlyShared(1),
            async () => await session.LockAfter(1, 5),
            async () => await session.ChargeInTransaction(1, 5),
        ];

        foreach (var call in calls)
        {
            var error = await Assert.That(call).Throws<InvalidOperationException>();

            await Assert
                .That(error!.Message)
                .Contains("'atomic'")
                .And.Contains("BeginTransactionAsync");
        }

        await Assert.That(log.Entries).IsEmpty();
        await Assert.That(await BalancesAsync(session)).IsEmpty();
    }

    [Test]
    public async Task A_lock_is_held_in_each_transaction_that_a_session_can_have()
    {
        await using var database = await CallDatabase.CreateAsync("postgres");

        await using (var session = await database.Factory.OpenSessionAsync())
        {
            await using var transaction = await session.BeginTransactionAsync();
            await session.OnlyLock(1);
            await session.LockAfter(2, 5);
            await Assert.That(await LocksAsync(database.Harness)).IsEqualTo(2);
        }

        await Assert.That(await LocksAsync(database.Harness)).IsEqualTo(0);

        await using var caller = await Caller.OpenAsync(database.Harness, "postgres");
        await caller.BeginAsync();
        await using var ofCaller = caller.Session();
        await ofCaller.OnlyShared(1);
        await Assert.That(await LocksAsync(database.Harness)).IsEqualTo(1);
    }

    // SQLite has no such lock, and what the application registered by the name is called.
    [Test]
    public async Task SQLite_asks_for_no_transaction()
    {
        await using var database = await CallDatabase.CreateAsync("sqlite");
        await using var session = await database.Factory.OpenSessionAsync();

        await session.OnlyLock(7);
        await session.LockAfter(8, 5);

        await Assert.That(await session.Charge(8, 5)).IsEqualTo(1);
        await Assert.That(await database.NotesAsync()).IsEquivalentTo(["7", "8", "8"]);
    }

    private static Task<int> ChargedAsync(CallDatabase database, Around around, int amount) =>
        around switch
        {
            Around.Block => ChargedInBlockAsync(database, amount),
            Around.Session => ChargedInSessionAsync(database, amount),
            _ => ChargedByCallerAsync(database, amount),
        };

    private static async Task<int> ChargedInBlockAsync(CallDatabase database, int amount)
    {
        await using var session = await database.Factory.OpenSessionAsync();

        return await session.Charge(1, amount);
    }

    private static async Task<int> ChargedInSessionAsync(CallDatabase database, int amount)
    {
        await using var session = await database.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();
        var count = await session.ChargeInTransaction(1, amount);
        await transaction.CommitAsync();

        return count;
    }

    private static async Task<int> ChargedByCallerAsync(CallDatabase database, int amount)
    {
        await using var caller = await Caller.OpenAsync(database.Harness, "postgres");
        await caller.BeginAsync();
        await using var session = caller.Session();
        var count = await session.ChargeInTransaction(1, amount);
        await caller.CommitAsync();

        return count;
    }

    private static async Task<IReadOnlyList<string>> BalancesAsync(ISession session) =>
        [.. (await session.Accounts().ToListAsync()).Select(x => $"{x.Id} {x.Balance}")];

    private static async Task<int> LocksAsync(ProviderHarness harness) =>
        int.Parse(
            (
                await harness.RowsAsync(
                    "SELECT count(*)::text FROM pg_locks WHERE locktype = 'advisory' AND granted "
                        + "AND database = (SELECT oid FROM pg_database WHERE datname = current_database())"
                )
            ).Single(),
            System.Globalization.CultureInfo.InvariantCulture
        );

    private static async Task WaitForTheLockAsync(ProviderHarness harness, Task waiting)
    {
        using var deadline = new CancellationTokenSource(Patience);

        while (
            (
                await harness.RowsAsync(
                    "SELECT pid::text FROM pg_stat_activity WHERE datname = current_database() "
                        + "AND wait_event_type = 'Lock' AND wait_event = 'advisory'"
                )
            ).Count == 0
        )
        {
            if (waiting.IsCompleted)
            {
                await waiting;

                throw new InvalidOperationException("The second did not wait for the lock.");
            }

            await Task.Delay(25, deadline.Token);
        }
    }

    // The tables of the harness, and the functions that goodb does not create.
    private sealed class CallDatabase : IAsyncDisposable
    {
        private readonly ConcurrentQueue<string> _registered = new();

        private CallDatabase(ProviderHarness harness, string provider, RecordedLog? log)
        {
            Harness = harness;
            IsSqlite = provider == "sqlite";

            Factory = IsSqlite
                ? GoodbSqlite.CreateSessionFactory(
                    harness.ConnectionString,
                    new SqliteOptions { LoggerFactory = log, ConfigureConnection = Register }
                )
                : GoodbPostgres.CreateSessionFactory(
                    harness.ConnectionString,
                    new PostgreSqlOptions { LoggerFactory = log }
                );
        }

        public ProviderHarness Harness { get; }

        public ISessionFactory Factory { get; }

        private bool IsSqlite { get; }

        public static async Task<CallDatabase> CreateAsync(string provider, RecordedLog? log = null)
        {
            var harness = await ProviderHarness.CreateAsync(provider);

            if (provider == "postgres")
            {
                foreach (var function in PostgresFunctions)
                {
                    await harness.ExecuteAsync(function);
                }
            }

            return new CallDatabase(harness, provider, log);
        }

        // What the functions were called with, in order.
        public async Task<IReadOnlyList<string>> NotesAsync() =>
            IsSqlite
                ? [.. _registered]
                : await Harness.RowsAsync("SELECT body FROM goodb_notes ORDER BY position");

        public async ValueTask DisposeAsync()
        {
            await Factory.DisposeAsync();
            await Harness.DisposeAsync();
        }

        private void Register(SqliteConnection connection)
        {
            connection.CreateFunction("lock_key", (long key) => Noted($"{key}"));
            connection.CreateFunction("goodb_note", (string text) => Noted(text));
            connection.CreateFunction("goodb_answer", (string text) => Noted(text));
            connection.CreateFunction("goodb_note_key", (long key) => Noted($"{key}"));
            connection.CreateFunction("goodb_note_time", (string moment) => Noted("true"));

            connection.CreateFunction(
                "goodb_refuse",
                string? (string text) => throw new SqliteException(text, 1)
            );
        }

        private string? Noted(string text)
        {
            _registered.Enqueue(text);

            return null;
        }
    }
}
