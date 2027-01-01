using System.Data.Common;
using System.Text.RegularExpressions;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.SameNullKeys;
using Microsoft.Data.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 101, #339: <c>matched by</c> over a <c>unique</c> whose nulls are the same, on both databases: a missing value
/// meets the row that has none.
/// </summary>
public sealed class SameNullKeysConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_update_meets_the_row_without_the_member_and_no_other(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenWithRoomsAsync(harness);

        await session.Save(1, null, 1, null, "house");
        await session.Save(2, 0, 1, null, "room 0");
        await session.Save(3, null, 1, 0m, "at no price");
        await session.Save(4, 7, 1, 1.0m, "room 7");

        var house = await session.Save(11, null, 1, null, "house, again");
        var room = await session.Save(12, 0, 1, null, "room 0, again");
        var free = await session.Save(13, null, 1, 0.00m, "at no price, again");
        var priced = await session.Save(14, 7, 1, 1.00m, "room 7, again");

        await Assert
            .That(new[] { house, room, free, priced }.Select(x => (x.Id, x.Meals, x.Version)))
            .IsEquivalentTo([
                (1, "house, again", 2),
                (2, "room 0, again", 2),
                (3, "at no price, again", 2),
                (4, "room 7, again", 2),
            ]);

        await Assert.That(await session.Menus()).Count().IsEqualTo(4);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_binding_without_a_value_meets_it_too(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenWithRoomsAsync(harness);

        await session.Save(1, null, 1, null, "house");
        await session.Save(2, 7, 2, null, "without a price");

        var met = await session.SaveLike(3, 2, 1, "changed");

        await Assert.That((met.Id, met.Meals)).IsEqualTo((1, "changed"));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_insert_keeps_discards_or_raises_the_row_that_it_meets(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenWithRoomsAsync(harness);

        foreach (
            var (id, room, price) in new (int, int?, decimal?)[] { (1, null, null), (2, 7, 1.0m) }
        )
        {
            await Assert
                .That((await session.Keep(id, Key(room), 1, price, "first")).Id)
                .IsEqualTo(id);

            var kept = await session.Keep(id + 10, Key(room), 1, price, "second");
            var discarded = await session.DiscardMenu(id + 10, Key(room), 1, price, "second");
            var refused = await session.RaiseOrKeep(id + 10, Key(room), 1, price, "second", 1);
            var raised = await session.RaiseOrKeep(id + 10, Key(room), 1, price, "second", 2);

            await Assert.That((kept.Id, kept.Meals)).IsEqualTo((id, "first"));
            await Assert.That(discarded).IsNull();
            await Assert.That((refused.Id, refused.Meals)).IsEqualTo((id, "first"));
            await Assert.That((raised.Id, raised.Meals)).IsEqualTo((id, "second"));
        }

        await Assert.That((await session.KeepOfTheHouse(20, 1, "third")).Id).IsEqualTo(1);
        await Assert.That((await session.KeepOfTheHouse(21, 2, "third")).Id).IsEqualTo(21);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_list_meets_the_rows_without_the_member(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenWithRoomsAsync(harness);

        await session.Save(1, null, 1, null, "house");
        await session.Save(2, 7, 1, 1.0m, "room 7");

        NewHouseMenu[] Items(string meals, int version) =>
            [
                new(13, null, 2, null, meals, version),
                new(12, Key(7), 1, 1.00m, meals, version),
                new(11, null, 1, null, meals, version),
            ];

        var kept = await session.KeepAll(Items("kept", 1));
        var discarded = await session.DiscardAll(Items("discarded", 1));
        await Assert.That(kept.Select(x => x.Id).SequenceEqual([13, 2, 1])).IsTrue();
        await Assert.That(kept.Select(x => x.Meals)).IsEquivalentTo(["kept", "room 7", "house"]);
        await Assert.That(discarded).IsEmpty();

        var saved = await session.SaveAllInOrder(Items("saved", 2));
        var newer = await session.SaveNewerInOrder(Items("newer", 3));
        await Assert.That(saved.Select(x => x.Id).SequenceEqual([13, 2, 1])).IsTrue();

        await Assert
            .That(
                newer
                    .Select(x => (x.Id, x.Meals))
                    .SequenceEqual([(13, "newer"), (2, "newer"), (1, "newer")])
            )
            .IsTrue();

        await session.SaveAll(Items("all", 4));
        await session.SaveAllNewer(Items("not newer", 4));

        await Assert
            .That((await session.Menus()).Select(x => (x.Id, x.Meals)))
            .IsEquivalentTo([(1, "all"), (2, "all"), (13, "all")]);
    }

    [Test]
    [Arguments("postgres", null, null)]
    [Arguments("sqlite", null, null)]
    [Arguments("postgres", 7, null)]
    [Arguments("sqlite", 7, null)]
    [Arguments("postgres", null, "1.0")]
    [Arguments("sqlite", null, "1.0")]
    public async Task A_key_twice_in_a_list_is_refused_with_a_value_and_without_one(
        string provider,
        int? room,
        string? written
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenWithRoomsAsync(harness);
        var price = written is null ? default(decimal?) : 1.0m;

        NewHouseMenu[] twice =
        [
            new(1, Key(room), 1, price, "a", 1),
            new(2, Key(room), 2, price, "b", 1),
            new(3, Key(room), 1, written is null ? null : 1.00m, "c", 1),
        ];

        await Assert
            .That(async () => await session.SaveAll(twice))
            .Throws<DuplicateKeyInListException>();

        await Assert
            .That(async () => await session.SaveAllNewer(twice))
            .Throws<DuplicateKeyInListException>();

        await Assert
            .That(async () => await session.SaveAllInOrder(twice))
            .Throws<DuplicateKeyInListException>();

        await Assert
            .That(async () => await session.SaveNewerInOrder(twice))
            .Throws<DuplicateKeyInListException>();

        await Assert.That(await session.Menus()).IsEmpty();

        // Nothing is changed twice by a 'keep', which gives the row to both items.
        var kept = await session.KeepAll(twice);
        await Assert.That(kept.Select(x => x.Id).SequenceEqual([1, 2, 1])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task With_a_condition_only_the_rows_of_the_index_are_met(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.KeepShift(1, null, null, false, "off");
        await session.KeepShift(2, null, null, false, "off too");
        await session.KeepShift(3, null, null, true, "on");
        await session.KeepShift(4, "a", null, true, "a");

        await Assert.That((await session.KeepShift(5, null, null, true, "x")).Id).IsEqualTo(3);
        await Assert.That((await session.KeepShift(6, "a", null, true, "x")).Id).IsEqualTo(4);
        await Assert.That((await session.SaveShift(7, null, null, "saved")).Id).IsEqualTo(3);
        await Assert.That((await session.SaveShift(8, "", null, "empty")).Id).IsEqualTo(8);

        // What the condition leaves out may repeat a missing value.
        await session.SaveShifts([
            new(9, null, null, false, "off"),
            new(10, null, null, false, "off"),
            new(11, null, null, true, "from a list"),
        ]);

        await Assert
            .That(async () =>
                await session.SaveShifts([
                    new(12, null, null, true, "twice"),
                    new(13, null, null, true, "twice"),
                ])
            )
            .Throws<DuplicateKeyInListException>();

        await Assert
            .That((await session.Shifts()).Select(x => (x.Id, x.Note)))
            .IsEquivalentTo([
                (1, "off"),
                (2, "off too"),
                (3, "from a list"),
                (4, "a"),
                (8, "empty"),
                (9, "off"),
                (10, "off"),
            ]);
    }

    // The constraint is what 'matched by' names, and a missing value is what the databases tell apart there: PostgreSQL
    // finds every unique index over the columns of the target, and SQLite the constraint alone.
    [Test]
    public async Task Beside_a_constraint_PostgreSQL_meets_the_row_without_the_member_and_SQLite_refuses_it()
    {
        await using var postgres = await ProviderHarness.CreateAsync("postgres");
        await using var sqlite = await ProviderHarness.CreateAsync("sqlite");
        await using var onPostgres = await postgres.Factory.OpenSessionAsync();
        await using var onSqlite = await sqlite.Factory.OpenSessionAsync();

        foreach (var session in new[] { onPostgres, onSqlite })
        {
            await session.SaveLocker(1, 1, "a", "first");
            await session.SaveLocker(2, 1, "a", "second");
            await session.SaveLocker(3, 1, null, "first");
        }

        await onPostgres.SaveLocker(4, 1, null, "second");

        await Assert
            .That(async () => await onSqlite.SaveLocker(4, 1, null, "second"))
            .Throws<DbException>();

        await Assert
            .That((await onPostgres.Lockers()).Select(x => (x.Id, x.Note)))
            .IsEquivalentTo([(1, "second"), (3, "second")]);

        await Assert
            .That((await onSqlite.Lockers()).Select(x => (x.Id, x.Note)))
            .IsEquivalentTo([(1, "second"), (3, "first")]);
    }

    [Test]
    public async Task Two_sessions_without_the_member_at_the_same_time_write_one_row_on_PostgreSQL()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var first = await OpenWithRoomsAsync(harness);
        await using var second = await harness.Factory.OpenSessionAsync();
        await using var third = await harness.Factory.OpenSessionAsync();

        await using var transaction = await first.BeginTransactionAsync();
        await first.Save(1, null, 1, null, "first");

        var updates = Task.Run(async () => await second.Save(2, null, 1, null, "second"));
        var keeps = Task.Run(async () => await third.Keep(3, null, 1, null, "third"));

        await Task.Delay(150);
        await Assert.That(updates.IsCompleted || keeps.IsCompleted).IsFalse();
        await transaction.CommitAsync();

        await Assert.That((await updates).Id).IsEqualTo(1);
        await Assert.That((await keeps).Id).IsEqualTo(1);
        await Assert.That((await first.Menus()).Single().Version).IsEqualTo(2);
    }

    [Test]
    public async Task Two_sessions_without_the_member_at_the_same_time_write_one_row_on_SQLite()
    {
        await using var database = await SqliteFileDatabase.CreateAsync("Default Timeout=10");
        await using var first = await database.Factory.OpenSessionAsync();
        await using var second = await database.Factory.OpenSessionAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var saves = new[] { (first, 1), (second, 2) }
            .Select(x =>
                Task.Run(async () =>
                {
                    await gate.Task;

                    return await x.Item1.Save(x.Item2, null, 1, null, "one");
                })
            )
            .ToList();

        gate.SetResult();
        var saved = await Task.WhenAll(saves);

        await Assert.That(saved[0].Id).IsEqualTo(saved[1].Id);
        await Assert.That((await first.Menus()).Single().Version).IsEqualTo(2);
    }

    [Test]
    public async Task PostgreSql_refuses_to_meet_a_row_that_a_policy_hides()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var factory = await RestrictedAsync(harness);

        await using (var high = await factory.OpenSessionAsync(ValuesOf(clearance: 10)))
        {
            await high.KeepSecret(1, null, 10, "hidden");
        }

        await using var low = await factory.OpenSessionAsync(ValuesOf(clearance: 1));

        await Assert
            .That(async () => await low.SaveSecret(2, 1, null, 1, "x"))
            .Throws<DbException>();

        await Assert
            .That(async () => await low.KeepSecret(2, null, 1, "x"))
            .Throws<InvalidOperationException>();

        await Assert
            .That(async () => await low.KeepSecrets([new(3, "seen", 1, "x"), new(4, null, 1, "x")]))
            .Throws<InvalidOperationException>();

        await Assert.That(await low.Secrets()).IsEmpty();

        // A row that is there and has no value in the key is no missing row.
        await low.KeepSecret(5, "seen", 1, "first");
        await using var other = await factory.OpenSessionAsync(ValuesOf(clearance: 10));
        var kept = await other.KeepSecrets([new(6, null, 1, "x"), new(7, "seen", 1, "x")]);
        await Assert.That(kept.Select(x => x.Id).SequenceEqual([1, 5])).IsTrue();
    }

    // What the server ran, over 200,000 rows: the row of the key is found by the index, for a null and for a value.
    [Test]
    [NotInParallel("explaining-postgres")]
    public async Task PostgreSql_finds_the_kept_row_by_the_index()
    {
        await using var harness = await ProviderHarness.CreateExplainingPostgresAsync();
        await using var session = await OpenWithRoomsAsync(harness);

        await harness.ExecuteAsync(
            """
            INSERT INTO same_null_keys.room (id) SELECT i FROM generate_series(100, 599) AS i;
            INSERT INTO same_null_keys.house_menu (id, room_id, week, price, meals, version)
              SELECT i, CASE WHEN i % 2 = 0 THEN NULL ELSE 100 + i % 500 END, i, CASE WHEN i % 3 = 0 THEN NULL ELSE i END, 'x', 1
              FROM generate_series(1, 200000) AS i;
            ANALYZE same_null_keys.house_menu;
            """
        );

        await Assert.That((await session.Keep(-1, null, 6, null, "x")).Id).IsEqualTo(6);
        await Assert.That((await session.Keep(-1, Key(101), 1, 1m, "x")).Id).IsEqualTo(1);

        var items = Enumerable
            .Range(1, 1000)
            .Select(x => new NewHouseMenu(
                -x,
                Key(x % 2 == 0 ? null : 100 + x % 500),
                x,
                x % 3 == 0 ? null : x,
                "x",
                1
            ))
            .ToList();

        var kept = await session.KeepAll(items);
        await Assert.That(kept.Select(x => x.Id).SequenceEqual(items.Select(x => -x.Id))).IsTrue();

        // What is logged after all the plans: the check of a foreign key has a nested loop too, and is there before them.
        const string end = "every plan was logged";
        await harness.ExecuteAsync($"SELECT '{end}'");

        var log = await harness.ServerLogWithAsync(end);

        // The foreign key of the empty table was checked by reading it.
        log = log[log.LastIndexOf("generate_series(1, 200000)", StringComparison.Ordinal)..];

        await Assert.That(log).Contains("Nested Loop Left Join");
        await Assert.That(Regex.Matches(log, @"room_id IS NULL\) AND \(week = ")).IsNotEmpty();
        await Assert.That(Regex.Matches(log, @"Index Cond: [^\n]*room_id = ")).IsNotEmpty();
        await Assert.That(log).DoesNotContain("Seq Scan on house_menu");
    }

    // The statements that the session sent, on its own connection, which has the collation and the functions of Goodb.
    [Test]
    [Arguments(false, "<expr>=? AND <expr>=? AND week=? AND <expr>=? AND <expr>=?")]
    // Whether the price is missing, the last of the key, is compared after the search: it tells a zero from no price alone.
    [Arguments(true, "<expr>=? AND <expr>=? AND week=? AND <expr>=?")]
    public async Task Sqlite_finds_the_kept_row_by_the_index(bool ofAList, string searched)
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        using var log = new RecordedLog();
        var opened = new List<SqliteConnection>();

        await using var factory = GoodbSqlite.CreateSessionFactory(
            harness.ConnectionString,
            new SqliteOptions { LoggerFactory = log, ConfigureConnection = opened.Add }
        );

        await using var session = await factory.OpenSessionAsync();
        await session.AddRoom(7);
        await session.Save(1, null, 1, null, "house");
        log.Clear();

        var kept = ofAList
            ? (await session.KeepAll([new(2, null, 1, null, "x", 1)])).Single()
            : await session.Keep(2, null, 1, null, "x");

        await Assert.That(kept.Id).IsEqualTo(1);

        // The one that reads the row follows the insert.
        var read = log.Entries.Last(x => x.Properties.ContainsKey("Sql")).Sql;
        await Assert.That(read).StartsWith("SELECT ");

        var plan = await PlanAsync(opened[^1], read);

        var reads = plan.Where(x => Regex.IsMatch(x, "^(SCAN|SEARCH) (__t|same_null_keys)"));

        await Assert
            .That(reads.Single())
            .StartsWith("SEARCH ")
            .And.EndsWith($" ({searched})")
            .Because(string.Join('\n', plan));
    }

    private static async Task<IReadOnlyList<string>> PlanAsync(
        SqliteConnection connection,
        string sql
    )
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + sql;

        foreach (var name in Regex.Matches(sql, "@p\\d+").Select(x => x.Value).Distinct())
        {
            command.Parameters.AddWithValue(name, DBNull.Value);
        }

        await using var reader = await command.ExecuteReaderAsync();
        var plan = new List<string>();

        while (await reader.ReadAsync())
        {
            plan.Add(reader.GetString(3));
        }

        return plan;
    }

    private static async Task<ISession> OpenWithRoomsAsync(ProviderHarness harness)
    {
        var session = await harness.Factory.OpenSessionAsync();
        await session.AddRoom(0);
        await session.AddRoom(7);

        return session;
    }

    private static RoomKey? Key(int? room) => room is { } id ? new RoomKey(id) : null;

    private static SameNullKeysSessionValues ValuesOf(int clearance) =>
        new() { Tenant = 1, Clearance = clearance };

    private static async Task<ISessionFactory> RestrictedAsync(ProviderHarness harness)
    {
        var role = "goodb_nulls_" + Guid.NewGuid().ToString("N")[..8];

        await harness.ExecuteAsync(
            $"""
            CREATE ROLE "{role}" LOGIN PASSWORD 'secret';
            GRANT USAGE ON SCHEMA same_null_keys TO "{role}";
            GRANT INSERT, SELECT, UPDATE ON TABLE same_null_keys.hidden_note TO "{role}";
            """
        );

        var builder = new NpgsqlConnectionStringBuilder(harness.ConnectionString)
        {
            Username = role,
            Password = "secret",
        };

        return GoodbPostgres.CreateSessionFactory(builder.ConnectionString);
    }
}
