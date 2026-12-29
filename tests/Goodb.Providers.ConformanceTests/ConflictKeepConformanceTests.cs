using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.ConflictKeep;
using Microsoft.Data.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 080 Part 2: <c>on conflict (…) keep</c> proved on real PostgreSQL and SQLite.</summary>
public sealed class ConflictKeepConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Plain_keep_inserts_or_returns_existing_row_untouched(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var created = await session.KeepTag(1, "alpha", "original");
        var kept = await session.KeepTag(2, "alpha", "ignored-update");

        await Assert.That(created.Id).IsEqualTo(1);
        await Assert.That(created.Note).IsEqualTo("original");
        await Assert.That(created.Version).IsEqualTo(0);

        await Assert.That(kept.Id).IsEqualTo(1);
        await Assert.That(kept.Note).IsEqualTo("original");
        await Assert.That(kept.Version).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Plain_keep_returning_null_optional_scalar_succeeds(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var createdNote = await session.KeepTagNote(1, "null-note", null);
        var keptNote = await session.KeepTagNote(2, "null-note", "new-note");

        await Assert.That(createdNote).IsNull();
        await Assert.That(keptNote).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Plain_keep_handles_optional_target_and_partial_index(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        // Optional target: NULL never conflicts and returns the inserted row from statement 1.
        var null1 = await session.KeepTagByCode(1, "n1", null);
        var null2 = await session.KeepTagByCode(2, "n2", null);
        var coded1 = await session.KeepTagByCode(3, "c1", "CODE");
        var coded2 = await session.KeepTagByCode(4, "c2", "CODE");

        await Assert.That(null1.Id).IsEqualTo(1);
        await Assert.That(null2.Id).IsEqualTo(2);
        await Assert.That(coded1.Id).IsEqualTo(3);
        await Assert.That(coded2.Id).IsEqualTo(3);

        // Partial unique index (where: active): inactive rows never conflict; active rows keep the existing active row.
        var inactive1 = await session.KeepLiveTag(10, "x", false);
        var inactive2 = await session.KeepLiveTag(11, "x", false);
        var active1 = await session.KeepLiveTag(12, "x", true);
        var active2 = await session.KeepLiveTag(13, "x", true);

        await Assert.That(inactive1.Id).IsEqualTo(10);
        await Assert.That(inactive2.Id).IsEqualTo(11);
        await Assert.That(active1.Id).IsEqualTo(12);
        await Assert.That(active2.Id).IsEqualTo(12);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Plain_keep_works_in_with_binding_atomic_and_callers_transaction(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var link1 = await session.EnsureTagAndLink(10, "shared", 100, "first");
        var link2 = await session.EnsureTagAndLink(20, "shared", 101, "second");

        await Assert.That(link1.Tag.Id).IsEqualTo(10);
        await Assert.That(link2.Tag.Id).IsEqualTo(10);

        var inAtomic = await session.EnsureTagAtomic(30, "shared");
        await Assert.That(inAtomic.Id).IsEqualTo(10);

        await using (var tx = await session.BeginTransactionAsync())
        {
            var inTx = await session.KeepTag(40, "shared", "tx");
            await Assert.That(inTx.Id).IsEqualTo(10);
            await tx.CommitAsync();
        }

        if (provider == "postgres")
        {
            await using var conn = new NpgsqlConnection(harness.ConnectionString);
            await conn.OpenAsync();
            await using var extTx = await conn.BeginTransactionAsync();
            await using var extSession = GoodbPostgres.CreateSession(conn, extTx);

            var kept = await extSession.KeepTag(50, "shared", "ext");
            await Assert.That(kept.Id).IsEqualTo(10);
            await extTx.CommitAsync();
        }
        else
        {
            await using var conn = new SqliteConnection(harness.ConnectionString);
            await conn.OpenAsync();
            await using var extTx = (SqliteTransaction)await conn.BeginTransactionAsync();
            await using var extSession = GoodbSqlite.CreateSession(conn, extTx);

            var kept = await extSession.KeepTag(50, "shared", "ext");
            await Assert.That(kept.Id).IsEqualTo(10);
            await extTx.CommitAsync();
        }
    }

    [Test]
    public async Task PostgreSql_keep_writes_nothing_keeps_ctid_xmin_fires_no_update_trigger_and_needs_no_update_right()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        // Fail loudly if ANY UPDATE trigger fires on conflict_keep.tag.
        await harness.ExecuteAsync(
            """
            CREATE FUNCTION conflict_keep.forbid_update() RETURNS trigger AS $$
            BEGIN
              RAISE EXCEPTION 'UPDATE trigger must not fire on keep';
            END;
            $$ LANGUAGE plpgsql;

            CREATE TRIGGER tag_forbid_update
              BEFORE UPDATE ON conflict_keep.tag
              FOR EACH ROW EXECUTE FUNCTION conflict_keep.forbid_update();
            """
        );

        var role = "goodb_noupdate_" + Guid.NewGuid().ToString("N")[..8];

        await harness.ExecuteAsync(
            $"""
            CREATE ROLE "{role}" LOGIN PASSWORD 'secret';
            GRANT USAGE ON SCHEMA conflict_keep TO "{role}";
            GRANT INSERT, SELECT ON TABLE conflict_keep.tag TO "{role}";
            GRANT INSERT, SELECT ON TABLE conflict_keep.gen_tag TO "{role}";
            """
        );

        var builder = new NpgsqlConnectionStringBuilder(harness.ConnectionString)
        {
            Username = role,
            Password = "secret",
        };

        await using var factory = GoodbPostgres.CreateSessionFactory(builder.ConnectionString);
        await using var session = await factory.OpenSessionAsync();

        var created = await session.KeepTag(1, "immutable", "v0");
        var before = await harness.RowsAsync(
            "SELECT ctid::text || '|' || xmin::text FROM conflict_keep.tag WHERE id = 1"
        );

        // Plain keep hit + list keep hit on a role with NO UPDATE privilege and a forbidding UPDATE trigger.
        var kept = await session.KeepTag(99, "immutable", "v1");

        var listKept = await session.KeepTagsOrdered([
            new NewTag(100, "immutable", "v2"),
            new NewTag(101, "fresh", "v0"),
        ]);

        var after = await harness.RowsAsync(
            "SELECT ctid::text || '|' || xmin::text FROM conflict_keep.tag WHERE id = 1"
        );

        await Assert.That(kept.Id).IsEqualTo(created.Id);
        await Assert.That(listKept.Select(x => x.Id).SequenceEqual([1, 101])).IsTrue();
        await Assert.That(after.SequenceEqual(before)).IsTrue();

        // Also works on a @generated identity key (where DO UPDATE SET id = ... would fail on PG).
        var g1 = await session.KeepGenTag("gen-one");
        var g2 = await session.KeepGenTag("gen-one");
        await Assert.That(g2.Id).IsEqualTo(g1.Id);
    }

    [Test]
    public async Task Sqlite_keep_fires_no_update_trigger()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");

        await harness.ExecuteAsync(
            """
            CREATE TRIGGER tag_forbid_update
            BEFORE UPDATE ON "conflict_keep.tag"
            BEGIN
              SELECT RAISE(ABORT, 'UPDATE trigger must not fire on keep');
            END;
            """
        );

        await using var session = await harness.Factory.OpenSessionAsync();
        var created = await session.KeepTag(1, "immutable", "v0");
        var kept = await session.KeepTag(2, "immutable", "v1");

        var listKept = await session.KeepTagsOrdered([
            new NewTag(3, "immutable", "v2"),
            new NewTag(4, "new", "v0"),
        ]);

        await Assert.That(kept.Id).IsEqualTo(created.Id);
        await Assert.That(listKept.Select(x => x.Id).SequenceEqual([1, 4])).IsTrue();
    }

    [Test]
    public async Task PostgreSql_plain_and_list_keep_take_one_round_trip()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var relay = StallingRelay.To(harness.ConnectionString);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            relay.Through(harness.ConnectionString)
        );

        await using var session = await factory.OpenSessionAsync();
        await session.AllTags().ToListAsync();

        relay.CountTrips();
        var first = await session.KeepTag(1, "trip-1", "a");
        await Assert.That(relay.Trips).IsEqualTo(1);
        await Assert.That(first.Id).IsEqualTo(1);

        relay.CountTrips();
        var second = await session.KeepTag(2, "trip-1", "b");
        await Assert.That(relay.Trips).IsEqualTo(1);
        await Assert.That(second.Id).IsEqualTo(1);

        relay.CountTrips();
        var list = await session.KeepTagsOrdered([
            new NewTag(3, "trip-2", "c"),
            new NewTag(4, "trip-1", "d"),
        ]);
        await Assert.That(relay.Trips).IsEqualTo(1);
        await Assert.That(list.Select(x => x.Id).SequenceEqual([3, 1])).IsTrue();
    }

    [Test]
    public async Task PostgreSql_race_of_two_transactions_returns_the_concurrently_committed_row()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        await using var connA = new NpgsqlConnection(harness.ConnectionString);
        await connA.OpenAsync();
        await using var txA = await connA.BeginTransactionAsync();

        // Tx A inserts 'raced' and holds the transaction open.
        await using (
            var cmd = new NpgsqlCommand(
                "INSERT INTO conflict_keep.tag (id, name, note, version) VALUES (777, 'raced', 'from-A', 0)",
                connA,
                txA
            )
        )
        {
            await cmd.ExecuteNonQueryAsync();
        }

        // Session B calls KeepTag('raced') in READ COMMITTED; its INSERT blocks waiting on Tx A.
        await using var sessionB = await harness.Factory.OpenSessionAsync();
        var taskB = Task.Run(async () => await sessionB.KeepTag(888, "raced", "from-B"));

        // Give Session B time to block on the unique key lock, then commit Tx A.
        await Task.Delay(150);
        await Assert.That(taskB.IsCompleted).IsFalse();
        await txA.CommitAsync();

        var resultB = await taskB;
        await Assert.That(resultB.Id).IsEqualTo(777);
        await Assert.That(resultB.Note).IsEqualTo("from-A");

        // Now test the same race for list keep!
        await using var txA2 = await connA.BeginTransactionAsync();

        await using (
            var cmd = new NpgsqlCommand(
                "INSERT INTO conflict_keep.tag (id, name, note, version) VALUES (778, 'raced-list', 'from-A2', 0)",
                connA,
                txA2
            )
        )
        {
            await cmd.ExecuteNonQueryAsync();
        }

        var taskListB = Task.Run(async () =>
            await sessionB.KeepTagsOrdered([
                new NewTag(900, "raced-list", "from-B2"),
                new NewTag(901, "brand-new", "from-B2"),
            ])
        );

        await Task.Delay(150);
        await Assert.That(taskListB.IsCompleted).IsFalse();
        await txA2.CommitAsync();

        var listResult = await taskListB;
        await Assert.That(listResult.Select(x => x.Id).SequenceEqual([778, 901])).IsTrue();
        await Assert.That(listResult[0].Note).IsEqualTo("from-A2");
    }

    [Test]
    public async Task PostgreSql_row_hidden_by_policy_throws_and_forbids_commit()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        var role = "goodb_kpol_" + Guid.NewGuid().ToString("N")[..8];

        await harness.ExecuteAsync(
            $"""
            CREATE ROLE "{role}" LOGIN PASSWORD 'secret';
            GRANT USAGE ON SCHEMA conflict_keep TO "{role}";
            GRANT INSERT, SELECT ON TABLE conflict_keep.secret_tag TO "{role}";
            """
        );

        var builder = new NpgsqlConnectionStringBuilder(harness.ConnectionString)
        {
            Username = role,
            Password = "secret",
        };

        await using var factory = GoodbPostgres.CreateSessionFactory(builder.ConnectionString);

        await using (
            var highClearance = await factory.OpenSessionAsync(
                new ConflictKeepSessionValues { Tenant = 1, Clearance = 10 }
            )
        )
        {
            await highClearance.KeepSecretTag(1, "secret-name", 10);
        }

        await using var lowClearance = await factory.OpenSessionAsync(
            new ConflictKeepSessionValues { Tenant = 1, Clearance = 1 }
        );

        await using (var tx = await lowClearance.BeginTransactionAsync())
        {
            await Assert
                .That(async () => await lowClearance.KeepSecretTag(2, "secret-name", 1))
                .Throws<InvalidOperationException>();

            await Assert
                .That(async () => await tx.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        await using (var tx = await lowClearance.BeginTransactionAsync())
        {
            await Assert
                .That(async () =>
                    await lowClearance.KeepSecretTagsOrdered([
                        new NewSecretTag(3, "visible-t1", 1),
                        new NewSecretTag(4, "secret-name", 1),
                    ])
                )
                .Throws<InvalidOperationException>();

            await Assert
                .That(async () => await tx.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        // Outside an explicit transaction, a hidden row aborts the batch's implicit transaction so nothing stays written.
        await Assert
            .That(async () =>
                await lowClearance.KeepSecretTagsOrdered([
                    new NewSecretTag(5, "visible-no-tx", 1),
                    new NewSecretTag(6, "secret-name", 1),
                ])
            )
            .Throws<InvalidOperationException>();

        await Assert.That(await lowClearance.AllSecretTags().ToListAsync()).IsEmpty();
    }

    // The statistics know other tenants and not this one: the database expects one row of it, and joins the list with all
    // of them for each item where the tenant is no part of the join.
    [Test]
    [NotInParallel("explaining-postgres")]
    public async Task PostgreSql_list_keep_joins_on_the_tenant_that_the_statistics_do_not_know()
    {
        const int Many = 2_000;

        await using var harness = await ProviderHarness.CreateExplainingPostgresAsync();
        var role = "goodb_kstat_" + Guid.NewGuid().ToString("N")[..8];

        await harness.ExecuteAsync(
            $"""
            CREATE ROLE "{role}" LOGIN PASSWORD 'secret';
            GRANT USAGE ON SCHEMA conflict_keep TO "{role}";
            GRANT INSERT, SELECT ON TABLE conflict_keep.secret_tag TO "{role}";
            ALTER TABLE conflict_keep.secret_tag SET (autovacuum_enabled = false);
            INSERT INTO conflict_keep.secret_tag (id, tenant_id, name, level)
              SELECT -i, 100 + i % 50, 'other-' || i, 1 FROM generate_series(1, 50000) AS i;
            ANALYZE conflict_keep.secret_tag;
            """
        );

        var builder = new NpgsqlConnectionStringBuilder(harness.ConnectionString)
        {
            Username = role,
            Password = "secret",
        };

        await using var factory = GoodbPostgres.CreateSessionFactory(builder.ConnectionString);

        await using var session = await factory.OpenSessionAsync(
            new ConflictKeepSessionValues { Tenant = 1, Clearance = 10 }
        );

        var tags = Enumerable
            .Range(1, Many)
            .Select(x => new NewSecretTag(x, $"name-{x}", 1))
            .ToList();

        var kept = await session.KeepSecretTagsOrdered(tags);
        var join = await JoinOfTheKeptRowsAsync(harness);

        await Assert.That(kept.Select(x => x.Id).SequenceEqual(tags.Select(x => x.Id))).IsTrue();
        await Assert
            .That(join)
            .StartsWith("Hash Cond")
            .Or.StartsWith("Merge Cond")
            .Or.StartsWith("Index Cond");
        await Assert.That(join).Contains("tenant_id");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task List_keep_handles_thousands_of_rows_duplicates_and_order(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        // Pre-seed some rows with distinct IDs.
        await session.KeepTagsOrdered([
            new NewTag(9001, "name-10", "pre-10"),
            new NewTag(9002, "name-500", "pre-500"),
            new NewTag(9003, "name-1999", "pre-1999"),
        ]);

        var random = new Random(80_002);
        var numbers = Enumerable.Range(1, 2000).ToList();

        for (var i = numbers.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (numbers[i], numbers[j]) = (numbers[j], numbers[i]);
        }

        // Duplicate 'name-10' and a brand new name 'dup-in-list' twice in the same list!
        var input = numbers.Select(n => new NewTag(n, $"name-{n}", $"new-{n}")).ToList();
        input.Insert(0, new NewTag(50001, "dup-in-list", "first-dup"));
        input.Add(new NewTag(50002, "dup-in-list", "second-dup"));
        input.Add(new NewTag(50003, "name-10", "dup-pre"));

        var returned = await session.KeepTagsOrdered(input);

        await Assert.That(returned.Count).IsEqualTo(input.Count);
        await Assert
            .That(returned.Select(x => x.Name).SequenceEqual(input.Select(x => x.Name)))
            .IsTrue();

        // The duplicate in the list gave the same row twice!
        await Assert.That(returned[0].Id).IsEqualTo(returned[^2].Id);

        // Pre-seeded rows kept their original IDs and notes!
        var pre10 = returned[^1];
        await Assert.That(pre10.Id).IsEqualTo(9001);
        await Assert.That(pre10.Note).IsEqualTo("pre-10");

        // Also test unordered list keep and atomic list keep!
        var unordered = await session.KeepTags([
            new NewTag(60001, "name-10", "x"),
            new NewTag(60002, "brand-new-u", "u"),
        ]);

        await Assert.That(unordered.Count).IsEqualTo(2);
        await Assert
            .That(unordered.Select(x => x.Id).Order().SequenceEqual([9001, 60002]))
            .IsTrue();

        var inAtomic = await session.KeepTagsAtomicOrdered([
            new NewTag(70001, "name-500", "a"),
            new NewTag(70002, "atomic-new", "b"),
        ]);

        await Assert.That(inAtomic.Select(x => x.Id).SequenceEqual([9002, 70002])).IsTrue();
    }

    [Test]
    public async Task PostgreSql_list_keep_citext_matches_case_insensitively()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.KeepCaseTagsOrdered([new NewCaseTag(100, "ALPHA", "existing")]);

        var returned = await session.KeepCaseTagsOrdered([
            new NewCaseTag(1, "beta", "new"),
            new NewCaseTag(2, "alpha", "ignored"),
            new NewCaseTag(3, "BETA", "dup"),
        ]);

        await Assert.That(returned.Select(x => x.Id).SequenceEqual([1, 100, 1])).IsTrue();
        await Assert.That(returned[1].Label).IsEqualTo("existing");
    }

    // The line of the plan that says how the kept rows meet the items: a condition of the join, or the filter of a loop.
    private static async Task<string> JoinOfTheKeptRowsAsync(ProviderHarness harness)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var join = Regex.Match(
                await harness.ServerLogAsync(),
                @"(Hash Cond|Merge Cond|Index Cond|Join Filter): [^\n]*__items\.[^\n]*"
            );

            if (join.Success)
            {
                return join.Value;
            }

            await Task.Delay(100);
        }

        return "no plan logged";
    }
}
