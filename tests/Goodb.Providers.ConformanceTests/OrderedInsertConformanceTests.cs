using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.OrderedInsert;
using Microsoft.Data.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 080 Part 1: <c>returning … order by row</c> proved on real PostgreSQL and SQLite.</summary>
public sealed class OrderedInsertConformanceTests
{
    private static readonly VenueKey Hall = new(1, 10);

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Thousands_of_shuffled_keys_return_in_exact_list_order(string provider)
    {
        await using var harness = await WithVenue(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var input = Shuffled(2500)
            .Select((id, i) => new NewShift(id, $"c-{id}", $"n-{i}"))
            .ToList();

        var returned = await session.AddShiftsOrdered(1, Hall, input);

        await Assert.That(returned.Count).IsEqualTo(input.Count);
        await Assert
            .That(returned.Select(x => x.Id).SequenceEqual(input.Select(x => x.Id)))
            .IsTrue();
        await Assert
            .That(returned.Select(x => x.Name).SequenceEqual(input.Select(x => x.Name)))
            .IsTrue();
    }

    [Test]
    [NotInParallel("explaining-postgres")]
    public async Task The_written_rows_are_not_compared_with_every_item_of_the_list()
    {
        await using var harness = await ProviderHarness.CreateExplainingPostgresAsync();
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddVenue(1, 10, "hall");

        var input = Shuffled(2500)
            .Select((id, i) => new NewShift(id, $"plan-{id}", $"n-{i}"))
            .ToList();

        await session.AddShiftsOrdered(1, Hall, input);

        var join = await JoinOfTheWrittenRowsAsync(harness);

        await Assert.That(join).Contains("Hash Cond");
    }

    [Test]
    [Arguments("postgres", true)]
    [Arguments("postgres", false)]
    [Arguments("sqlite", true)]
    [Arguments("sqlite", false)]
    public async Task Ignore_finds_the_item_of_a_row_whose_unique_members_are_missing(
        string provider,
        bool isForAnyKey
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        List<NewTicket> input =
        [
            new(3, null, "a", null),
            new(1, "ada", "b", null),
            new(4, "ada", "c", 7),
            new(2, null, "d", 7),
        ];

        var returned = isForAnyKey
            ? await session.IgnoreTicketsAnyOrdered(input)
            : await session.IgnoreTicketsByNickOrdered(input);

        await Assert.That(string.Join(",", returned.Select(x => x.Id))).IsEqualTo("3,1,2");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Returning_without_the_key_preserves_list_order(string provider)
    {
        await using var harness = await WithVenue(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var input = Shuffled(500)
            .Select((id, i) => new NewShift(id, $"k-{id}", $"label-{i}"))
            .ToList();

        var names = await session.AddShiftsNamesOrdered(1, Hall, input);

        await Assert.That(names.SequenceEqual(input.Select(x => x.Name))).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Parameter_key_with_ignore_returns_only_the_winning_row(string provider)
    {
        await using var harness = await WithVenue(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var returned = await session.AddOneParamKeyOrdered(
            1,
            Hall,
            42,
            [new NewShift(1, "first", "first"), new NewShift(2, "second", "second")]
        );

        await Assert.That(returned.Count).IsEqualTo(1);
        await Assert.That(returned[0].Id).IsEqualTo(42);
        await Assert.That(returned[0].Code).IsEqualTo("first");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Thousands_of_generated_keys_return_in_exact_list_order(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var input = Shuffled(2500).Select(n => new NewStep($"step-{n}")).ToList();

        var returned = await session.AddStepsOrdered(input);

        await Assert.That(returned.Count).IsEqualTo(input.Count);
        await Assert
            .That(returned.Select(x => x.Label).SequenceEqual(input.Select(x => x.Label)))
            .IsTrue();

        var extra = Shuffled(500).Select(n => new NewStep($"extra-{n}")).ToList();
        var labels = await session.AddStepsLabelsOrdered(extra);

        await Assert.That(labels.Count).IsEqualTo(500);
        await Assert.That(labels.SequenceEqual(extra.Select(x => x.Label))).IsTrue();

        // What is computed of each row is in the order too (127).
        var computed = await session.AddStepsComputedOrdered(
            [new("zz"), new("a"), new("mmm")],
            "a"
        );

        await Assert
            .That(
                computed.SequenceEqual([
                    new(2, false, "zz"),
                    new(1, true, "a"),
                    new(3, false, "mmm"),
                ])
            )
            .IsTrue();
    }

    [Test]
    public async Task Generated_key_order_by_row_works_for_a_role_without_sequence_usage()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        var role = "goodb_noseq_" + Guid.NewGuid().ToString("N")[..8];

        await harness.ExecuteAsync(
            $"""
            CREATE ROLE "{role}" LOGIN PASSWORD 'secret';
            GRANT USAGE ON SCHEMA ordered_insert TO "{role}";
            GRANT INSERT, SELECT ON TABLE ordered_insert.step TO "{role}";
            REVOKE ALL ON SEQUENCE ordered_insert.step_id_seq FROM "{role}";
            """
        );

        var builder = new NpgsqlConnectionStringBuilder(harness.ConnectionString)
        {
            Username = role,
            Password = "secret",
        };

        await using var factory = GoodbPostgres.CreateSessionFactory(builder.ConnectionString);
        await using var session = await factory.OpenSessionAsync();

        var input = Shuffled(200).Select(n => new NewStep($"noseq-{n}")).ToList();
        var returned = await session.AddStepsOrdered(input);

        await Assert
            .That(returned.Select(x => x.Label).SequenceEqual(input.Select(x => x.Label)))
            .IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Volatile_default_key_is_computed_once_and_preserves_order(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        var input = Shuffled(200).Select(n => new NewVolatileItem($"vol-{n}")).ToList();

        IReadOnlyList<VolatileItem> returned;

        if (provider == "sqlite")
        {
            await using var conn = new SqliteConnection(harness.ConnectionString);
            await conn.OpenAsync();
            conn.CreateFunction("goodb_next_uuid", () => Guid.NewGuid().ToString("D"));
            await using var session = GoodbSqlite.CreateSession(conn);
            returned = await session.AddVolatileOrdered(input);
        }
        else
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            returned = await session.AddVolatileOrdered(input);
        }

        await Assert.That(returned.Count).IsEqualTo(input.Count);
        await Assert
            .That(returned.Select(x => x.Label).SequenceEqual(input.Select(x => x.Label)))
            .IsTrue();
        await Assert.That(returned.Select(x => x.Id).Distinct().Count()).IsEqualTo(input.Count);

        await using var check = await harness.Factory.OpenSessionAsync();
        var stored = await check.AllVolatile().ToListAsync();
        var byId = stored.ToDictionary(x => x.Id, x => x.Label);

        await Assert.That(returned.All(x => byId[x.Id] == x.Label)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task On_conflict_update_matches_existing_rows_that_have_another_key(
        string provider
    )
    {
        await using var harness = await WithVenue(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        // Pre-seed two rows whose PKs (900, 901) differ from the PKs proposed by the upsert (10, 20).
        await session.AddShiftsOrdered(
            1,
            Hall,
            [new NewShift(900, "existing-a", "old-a"), new NewShift(901, "existing-b", "old-b")]
        );

        var input = new List<NewShift>
        {
            new(30, "new-1", "first"),
            new(10, "existing-b", "updated-b"),
            new(5, "new-2", "third"),
            new(20, "existing-a", "updated-a"),
        };

        var returned = await session.UpsertShiftsByCodeOrdered(1, Hall, input);

        await Assert.That(returned.Count).IsEqualTo(4);
        await Assert
            .That(
                returned
                    .Select(x => x.Code)
                    .SequenceEqual(["new-1", "existing-b", "new-2", "existing-a"])
            )
            .IsTrue();
        await Assert.That(returned.Select(x => x.Id).SequenceEqual([30, 901, 5, 900])).IsTrue();
        await Assert
            .That(
                returned
                    .Select(x => x.Name)
                    .SequenceEqual(["first", "updated-b", "third", "updated-a"])
            )
            .IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task On_conflict_update_refuses_a_target_twice_in_the_list(string provider)
    {
        await using var harness = await WithVenue(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var failure = await Assert
            .That(async () =>
                await session.UpsertShiftsByCodeOrdered(
                    1,
                    Hall,
                    [new NewShift(1, "dup", "first"), new NewShift(2, "dup", "second")]
                )
            )
            .Throws<DuplicateKeyInListException>();

        await Assert.That(failure!.Entity).IsEqualTo("ordered_insert.Shift");
        await Assert.That(failure.Members.SequenceEqual(["code"])).IsTrue();

        await Assert.That(await session.AllShifts().ToListAsync()).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task On_conflict_ignore_omits_ignored_items_and_keeps_relative_order(
        string provider
    )
    {
        await using var harness = await WithVenue(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddShiftsOrdered(1, Hall, [new NewShift(50, "taken", "existing")]);

        var returned = await session.IgnoreShiftsByCodeOrdered(
            1,
            Hall,
            [
                new NewShift(99, "b", "first-new"),
                new NewShift(1, "taken", "skipped"),
                new NewShift(2, "a", "second-new"),
                new NewShift(3, "b", "dup-in-list"),
            ]
        );

        await Assert.That(returned.Select(x => x.Id).SequenceEqual([99, 2])).IsTrue();

        var dupId = await session.IgnoreShiftsByIdOrdered(
            1,
            Hall,
            [
                new NewShift(77, "u1", "winner"),
                new NewShift(77, "u2", "loser"),
                new NewShift(12, "u3", "second"),
            ]
        );

        await Assert.That(dupId.Select(x => x.Id).SequenceEqual([77, 12])).IsTrue();
        await Assert.That(dupId[0].Name).IsEqualTo("winner");

        // An earlier item ignored on a secondary unique key must not lend its position to a later item with the same PK.
        var reusedPkByCode = await session.IgnoreShiftsByCodeOrdered(
            1,
            Hall,
            [
                new NewShift(200, "taken", "ignored-first"),
                new NewShift(201, "mid-1", "middle"),
                new NewShift(200, "fresh-1", "inserted-last"),
            ]
        );

        await Assert.That(reusedPkByCode.Select(x => x.Id).SequenceEqual([201, 200])).IsTrue();

        var reusedPkAny = await session.IgnoreShiftsAnyOrdered(
            1,
            Hall,
            [
                new NewShift(300, "taken", "ignored-first"),
                new NewShift(301, "mid-2", "middle"),
                new NewShift(300, "fresh-2", "inserted-last"),
            ]
        );

        await Assert.That(reusedPkAny.Select(x => x.Id).SequenceEqual([301, 300])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task On_conflict_ignore_over_partial_unique_index_keeps_relative_order(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.IgnoreTaggedByCodeOrdered([new NewTagged(1, "x", true)]);

        var byCode = await session.IgnoreTaggedByCodeOrdered([
            new NewTagged(200, "x", true),
            new NewTagged(201, "y", true),
            new NewTagged(200, "x", false),
        ]);

        await Assert.That(byCode.Select(x => x.Id).SequenceEqual([201, 200])).IsTrue();

        var any = await session.IgnoreTaggedAnyOrdered([
            new NewTagged(300, "x", true),
            new NewTagged(301, "z", true),
            new NewTagged(300, "x", false),
        ]);

        await Assert.That(any.Select(x => x.Id).SequenceEqual([301, 300])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Generated_key_with_ignore_keeps_relative_order(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddStepsOrdered([new NewStep("already")]);

        var returned = await session.IgnoreStepsOrdered([
            new NewStep("z"),
            new NewStep("already"),
            new NewStep("a"),
            new NewStep("z"),
            new NewStep("m"),
        ]);

        await Assert.That(returned.Select(x => x.Label).SequenceEqual(["z", "a", "m"])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_failure_in_the_middle_leaves_nothing_written(string provider)
    {
        await using var harness = await WithVenue(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddShiftsOrdered(1, Hall, [new NewShift(500, "boom", "pre")]);

        var items = new List<NewShift>();

        for (var i = 0; i < 10; i++)
        {
            items.Add(new NewShift(100 + i, i == 5 ? "boom" : $"ok-{i}", $"n-{i}"));
        }

        await Assert
            .That(async () => await session.AddShiftsOrdered(1, Hall, items))
            .Throws<Exception>();

        var stored = await session.AllShifts().ToListAsync();
        await Assert.That(stored.Count).IsEqualTo(1);
        await Assert.That(stored[0].Id).IsEqualTo(500);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_key_of_another_owner_refuses_the_whole_list(string provider)
    {
        await using var harness = await WithVenue(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddVenue(2, 20, "other");

        await Assert
            .That(async () =>
                await session.PlaceShiftsOrdered(
                    1,
                    [
                        new PlacedShift(1, "a", "a", Hall),
                        new PlacedShift(2, "b", "b", new VenueKey(2, 20)),
                    ]
                )
            )
            .Throws<SharedPartMismatchException>();

        await Assert.That(await session.AllShifts().ToListAsync()).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Works_inside_atomic_with_and_callers_transaction(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var input1 = new List<NewShift>
        {
            new(30, "a30", "n30"),
            new(10, "a10", "n10"),
            new(20, "a20", "n20"),
        };

        var inAtomic = await session.OpenVenueAndAddShiftsOrdered(1, 1, "v1", input1);
        await Assert.That(inAtomic.Select(x => x.Id).SequenceEqual([30, 10, 20])).IsTrue();

        var input2 = new List<NewShift> { new(60, "b60", "n60"), new(40, "b40", "n40") };

        var inWith = await session.WithVenueThenShiftsOrdered(1, 2, "v2", input2);
        await Assert.That(inWith.Select(x => x.Id).SequenceEqual([60, 40])).IsTrue();

        await using (var tx = await session.BeginTransactionAsync())
        {
            var inTx = await session.AddShiftsOrdered(
                1,
                new VenueKey(1, 1),
                [new NewShift(90, "c90", "n90"), new NewShift(80, "c80", "n80")]
            );

            await Assert.That(inTx.Select(x => x.Id).SequenceEqual([90, 80])).IsTrue();
            await tx.CommitAsync();
        }

        // Caller's external connection + transaction (051).
        if (provider == "postgres")
        {
            await using var conn = new NpgsqlConnection(harness.ConnectionString);
            await conn.OpenAsync();
            await using var extTx = await conn.BeginTransactionAsync();
            await using var extSession = GoodbPostgres.CreateSession(conn, extTx);

            var inCallerTx = await extSession.AddShiftsOrdered(
                1,
                new VenueKey(1, 1),
                [new NewShift(105, "d105", "n105"), new NewShift(101, "d101", "n101")]
            );

            await Assert.That(inCallerTx.Select(x => x.Id).SequenceEqual([105, 101])).IsTrue();
            await extTx.CommitAsync();
        }
        else
        {
            await using var conn = new SqliteConnection(harness.ConnectionString);
            await conn.OpenAsync();
            await using var extTx = (SqliteTransaction)await conn.BeginTransactionAsync();
            await using var extSession = GoodbSqlite.CreateSession(conn, extTx);

            var inCallerTx = await extSession.AddShiftsOrdered(
                1,
                new VenueKey(1, 1),
                [new NewShift(105, "d105", "n105"), new NewShift(101, "d101", "n101")]
            );

            await Assert.That(inCallerTx.Select(x => x.Id).SequenceEqual([105, 101])).IsTrue();
            await extTx.CommitAsync();
        }
    }

    [Test]
    public async Task PostgreSql_ordered_insert_is_one_round_trip()
    {
        await using var harness = await WithVenue("postgres");
        var log = new RecordedLog();

        await using var factory = GoodbPostgres.CreateSessionFactory(
            harness.ConnectionString,
            log.ForPostgreSql()
        );

        await using var session = await factory.OpenSessionAsync();

        var input = Shuffled(100)
            .Select((id, i) => new NewShift(id, $"rt-{id}", $"n-{i}"))
            .ToList();

        var returned = await session.AddShiftsOrdered(1, Hall, input);

        await Assert.That(returned.Count).IsEqualTo(100);
        await Assert.That(log.Entries.Count(x => x.Properties.ContainsKey("Sql"))).IsEqualTo(1);
    }

    [Test]
    public async Task PostgreSql_works_under_a_policy_with_session_values_and_composite_key()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        var role = "goodb_pol_" + Guid.NewGuid().ToString("N")[..8];

        await harness.ExecuteAsync(
            $"""
            CREATE ROLE "{role}" LOGIN PASSWORD 'secret';
            GRANT USAGE ON SCHEMA ordered_insert TO "{role}";
            GRANT INSERT, SELECT ON TABLE ordered_insert.tenant_note TO "{role}";
            """
        );

        var builder = new NpgsqlConnectionStringBuilder(harness.ConnectionString)
        {
            Username = role,
            Password = "secret",
        };

        await using var factory = GoodbPostgres.CreateSessionFactory(builder.ConnectionString);

        await using var session = await factory.OpenSessionAsync(
            new OrderedInsertSessionValues { Tenant = 7 }
        );

        var input = Shuffled(100).Select((id, i) => new NewTenantNote(id, $"note-{i}")).ToList();

        var returned = await session.AddTenantNotesOrdered(input);

        await Assert
            .That(returned.Select(x => x.Id).SequenceEqual(input.Select(x => x.Id)))
            .IsTrue();
        await Assert.That(returned.All(x => x.TenantId == 7)).IsTrue();
    }

    [Test]
    public async Task PostgreSql_citext_conflict_target_matches_case_insensitively_in_order()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.UpsertCaseTagsOrdered([new NewCaseTag(100, "ALPHA", "old")]);

        var returned = await session.UpsertCaseTagsOrdered([
            new NewCaseTag(2, "beta", "second"),
            new NewCaseTag(1, "alpha", "updated"),
        ]);

        await Assert.That(returned.Select(x => x.Id).SequenceEqual([2, 100])).IsTrue();
        await Assert
            .That(returned.Select(x => x.Label).SequenceEqual(["second", "updated"]))
            .IsTrue();
    }

    [Test]
    public async Task PostgreSql_trigger_that_replaces_key_throws_and_forbids_commit()
    {
        await using var harness = await WithVenue("postgres");

        await harness.ExecuteAsync(
            """
            CREATE FUNCTION ordered_insert.rewrite_shift_id() RETURNS trigger AS $$
            BEGIN
              NEW.id := NEW.id + 10000;
              RETURN NEW;
            END;
            $$ LANGUAGE plpgsql;

            CREATE TRIGGER shift_rewrite_id
              BEFORE INSERT ON ordered_insert.shift
              FOR EACH ROW EXECUTE FUNCTION ordered_insert.rewrite_shift_id();
            """
        );

        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var tx = await session.BeginTransactionAsync())
        {
            await Assert
                .That(async () =>
                    await session.AddShiftsOrdered(1, Hall, [new NewShift(1, "t1", "one")])
                )
                .Throws<InvalidOperationException>();

            await Assert
                .That(async () => await tx.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        // Outside an explicit transaction, the server-side failure aborts the statement so nothing stays written.
        await Assert
            .That(async () =>
                await session.AddShiftsOrdered(1, Hall, [new NewShift(2, "t2", "two")])
            )
            .Throws<InvalidOperationException>();

        await Assert.That(await session.AllShifts().ToListAsync()).IsEmpty();
    }

    // The line of the plan that says how the rows written meet the items: 'Hash Cond', or the 'Join Filter' of a loop.
    private static async Task<string> JoinOfTheWrittenRowsAsync(ProviderHarness harness)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var log = await harness.ServerLogAsync();

            var join = Regex.Match(
                log,
                @"(Hash Cond|Merge Cond|Join Filter): [^\n]*__written\.__k0[^\n]*"
            );

            if (join.Success)
            {
                return join.Value;
            }

            await Task.Delay(100);
        }

        return "no plan logged";
    }

    private static async Task<ProviderHarness> WithVenue(string provider)
    {
        var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddVenue(1, 10, "hall");

        return harness;
    }

    private static List<int> Shuffled(int count)
    {
        var random = new Random(80_001);
        var values = Enumerable.Range(1, count).ToList();

        for (var i = values.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (values[i], values[j]) = (values[j], values[i]);
        }

        return values;
    }
}
