using System.Data.Common;
using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.MatchedBy;
using Microsoft.Data.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 083: <c>matched by … else</c> proved on PostgreSQL and SQLite.</summary>
public sealed class MatchedByConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Insert_and_update_sides_handle_absent_and_present_rows_with_same_except_and_override(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        // Insert side: absent row inserted, present row updated via 'same except p.first_visit, p.note { p.visits += 1 }'.
        var created = await session.VisitPageInsert(1, "/home", 100, "initial");

        await Assert.That(created.Id).IsEqualTo(1);
        await Assert.That(created.FirstVisit).IsEqualTo(100);
        await Assert.That(created.LastVisit).IsEqualTo(100);
        await Assert.That(created.Visits).IsEqualTo(1);
        await Assert.That(created.Note).IsEqualTo("initial");
        await Assert.That(created.Version).IsEqualTo(0);

        var updated = await session.VisitPageInsert(99, "/home", 200, "ignored-note");

        await Assert.That(updated.Id).IsEqualTo(1);
        await Assert.That(updated.FirstVisit).IsEqualTo(100);
        await Assert.That(updated.LastVisit).IsEqualTo(200);
        await Assert.That(updated.Visits).IsEqualTo(2);
        await Assert.That(updated.Note).IsEqualTo("initial");
        await Assert.That(updated.Version).IsEqualTo(1);

        // Update side: absent row inserted via 'else insert same except p.note', present row updated.
        var insertedFromUpdate = await session.VisitPageUpdate(
            2,
            "/about",
            300,
            "ignored-on-insert"
        );

        await Assert.That(insertedFromUpdate.Id).IsEqualTo(2);
        await Assert.That(insertedFromUpdate.FirstVisit).IsEqualTo(300);
        await Assert.That(insertedFromUpdate.LastVisit).IsEqualTo(300);
        await Assert.That(insertedFromUpdate.Visits).IsEqualTo(1);
        await Assert.That(insertedFromUpdate.Note).IsNull();
        await Assert.That(insertedFromUpdate.Version).IsEqualTo(0);

        var updatedFromUpdate = await session.VisitPageUpdate(88, "/about", 400, "updated-note");

        await Assert.That(updatedFromUpdate.Id).IsEqualTo(2);
        await Assert.That(updatedFromUpdate.FirstVisit).IsEqualTo(300);
        await Assert.That(updatedFromUpdate.LastVisit).IsEqualTo(400);
        await Assert.That(updatedFromUpdate.Visits).IsEqualTo(2);
        await Assert.That(updatedFromUpdate.Note).IsEqualTo("updated-note");
        await Assert.That(updatedFromUpdate.Version).IsEqualTo(1);

        // Update side without 'returning' returns int count.
        var countInserted = await session.VisitPageUpdateCount(3, "/docs", 500);
        var countUpdated = await session.VisitPageUpdateCount(77, "/docs", 600);

        await Assert.That(countInserted).IsEqualTo(1);
        await Assert.That(countUpdated).IsEqualTo(1);

        // 'else discard' without 'matched by' matches any unique key (PK or @unique).
        await Assert.That(await session.InsertPageDiscardAny(1, "/brand-new", 700)).IsNull();
        await Assert.That(await session.InsertPageDiscardAny(4, "/home", 700)).IsNull();
        var fresh = await session.InsertPageDiscardAny(4, "/fresh", 700);
        await Assert.That(fresh).IsNotNull();
        await Assert.That(fresh!.Id).IsEqualTo(4);

        // 'else keep' returns existing row untouched without incrementing version.
        var kept = await session.InsertPageKeep(5, "/home", 800);

        await Assert.That(kept.Id).IsEqualTo(1);
        await Assert.That(kept.LastVisit).IsEqualTo(200);
        await Assert.That(kept.Version).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Reference_in_matched_by_and_partial_index_work_from_both_sides(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var site = await session.CreateSite(1, "main");

        var sp1 = await session.RecordSitePageInsert(10, site.Id, "/news", 3);
        var sp2 = await session.RecordSitePageInsert(11, site.Id, "/news", 4);
        var sp3 = await session.RecordSitePageUpdate(12, new SiteKey(site.Id), "/news", 5);
        var sp4 = await session.RecordSitePageUpdate(13, new SiteKey(site.Id), "/blog", 2);

        await Assert.That(sp1.Id).IsEqualTo(10);
        await Assert.That(sp1.Hits).IsEqualTo(3);
        await Assert.That(sp2.Id).IsEqualTo(10);
        await Assert.That(sp2.Hits).IsEqualTo(7);
        await Assert.That(sp3.Id).IsEqualTo(10);
        await Assert.That(sp3.Hits).IsEqualTo(12);
        await Assert.That(sp4.Id).IsEqualTo(13);
        await Assert.That(sp4.Hits).IsEqualTo(2);

        // Partial unique index: inactive rows never conflict; active rows merge from both sides.
        var inactive1 = await session.UpsertCouponInsert(1, "SAVE10", false, "old-a");
        var inactive2 = await session.UpsertCouponInsert(2, "SAVE10", false, "old-b");
        var active1 = await session.UpsertCouponInsert(3, "SAVE10", true, "spring");
        var active2 = await session.UpsertCouponInsert(4, "SAVE10", true, "summer");
        var active3 = await session.UpsertCouponUpdate(5, "SAVE10", "autumn");
        var activeNew = await session.UpsertCouponUpdate(6, "SAVE20", "winter");

        await Assert.That(inactive1.Id).IsEqualTo(1);
        await Assert.That(inactive2.Id).IsEqualTo(2);
        await Assert.That(active1.Id).IsEqualTo(3);
        await Assert.That(active2.Id).IsEqualTo(3);
        await Assert.That(active2.Label).IsEqualTo("summer");
        await Assert.That(active3.Id).IsEqualTo(3);
        await Assert.That(active3.Label).IsEqualTo("autumn");
        await Assert.That(activeNew.Id).IsEqualTo(6);
        await Assert.That(activeNew.Active).IsTrue();
        await Assert.That(activeNew.Label).IsEqualTo("winter");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Conditional_if_holds_refuses_and_handles_missing_value_without_firing_update_trigger(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        // Install a real AFTER UPDATE trigger to prove FR-012 ("no value, no version, no trigger of UPDATE").
        if (provider == "postgres")
        {
            await harness.ExecuteAsync(
                """
                CREATE TABLE matched_by.update_audit (reading_id int NOT NULL);
                CREATE FUNCTION matched_by.log_reading_update() RETURNS trigger AS $$
                BEGIN
                    INSERT INTO matched_by.update_audit (reading_id) VALUES (NEW.id);
                    RETURN NEW;
                END;
                $$ LANGUAGE plpgsql;
                CREATE TRIGGER trg_reading_update
                AFTER UPDATE ON matched_by.reading
                FOR EACH ROW EXECUTE FUNCTION matched_by.log_reading_update();
                """
            );
        }
        else
        {
            await harness.ExecuteAsync(
                """
                CREATE TABLE matched_by_update_audit (reading_id INTEGER NOT NULL);
                CREATE TRIGGER trg_reading_update
                AFTER UPDATE ON "matched_by.reading"
                BEGIN
                    INSERT INTO matched_by_update_audit (reading_id) VALUES (NEW.id);
                END;
                """
            );
        }

        await using var session = await harness.Factory.OpenSessionAsync();

        // Insert new row (seen_at = 10).
        var inserted = await session.RecordReadingDiscard(1, 10, "v1");

        await Assert.That(inserted).IsNotNull();
        await Assert.That(inserted!.Val).IsEqualTo("v1");
        await Assert.That(inserted.Version).IsEqualTo(0);
        await Assert.That(await UpdateTriggerCountAsync(harness, provider)).IsEqualTo(0);

        // Older reading (seen_at = 5): 'if' does not hold -> discard returns null, no version bump, no trigger.
        var stale = await session.RecordReadingDiscard(1, 5, "stale");
        var staleWithoutReturning = await session.RecordReadingDiscardCount(1, 5, "stale-count");

        await Assert.That(stale).IsNull();
        await Assert.That(staleWithoutReturning).IsNull();
        await Assert.That(await UpdateTriggerCountAsync(harness, provider)).IsEqualTo(0);

        // Older reading with 'else keep': returns stored row untouched, no version bump, no trigger.
        var kept = await session.RecordReadingKeep(1, 5, "stale-keep");

        await Assert.That(kept.Id).IsEqualTo(1);
        await Assert.That(kept.SeenAt).IsEqualTo(10);
        await Assert.That(kept.Val).IsEqualTo("v1");
        await Assert.That(kept.Version).IsEqualTo(0);
        await Assert.That(await UpdateTriggerCountAsync(harness, provider)).IsEqualTo(0);

        // Newer reading (seen_at = 20): 'if' holds -> updated, version = 1, trigger fires once.
        var newer = await session.RecordReadingKeep(1, 20, "v2");

        await Assert.That(newer.SeenAt).IsEqualTo(20);
        await Assert.That(newer.Val).IsEqualTo("v2");
        await Assert.That(newer.Version).IsEqualTo(1);
        await Assert.That(await UpdateTriggerCountAsync(harness, provider)).IsEqualTo(1);

        // Missing value trap (FR-012): comparison with stored NULL never holds.
        await session.SeedReadingNull(2, "null-stored");

        var againstStoredNull = await session.RecordReadingDiscard(2, 10, "should-not-win");
        var keptStoredNull = await session.RecordReadingKeep(2, 10, "should-not-win-keep");

        await Assert.That(againstStoredNull).IsNull();
        await Assert.That(keptStoredNull.SeenAt).IsNull();
        await Assert.That(keptStoredNull.Val).IsEqualTo("null-stored");
        await Assert.That(keptStoredNull.Version).IsEqualTo(0);
        await Assert.That(await UpdateTriggerCountAsync(harness, provider)).IsEqualTo(1);

        // Guarded condition 'if r.seen_at is null || r.seen_at <= seen_at' DOES update stored NULL.
        var guarded = await session.RecordReadingNullGuarded(2, 10, "filled");

        await Assert.That(guarded.SeenAt).IsEqualTo(10);
        await Assert.That(guarded.Val).IsEqualTo("filled");
        await Assert.That(guarded.Version).IsEqualTo(1);
        await Assert.That(await UpdateTriggerCountAsync(harness, provider)).IsEqualTo(2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Conditional_list_handles_older_newer_missing_and_new_rows_with_discard_and_keep(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        // Seed: id=1 (seen_at=10), id=2 (seen_at=20), id=3 (seen_at=null).
        await session.RecordReadingsDiscard([
            new ReadingInput(1, 10, "s1"),
            new ReadingInput(2, 20, "s2"),
        ]);

        await session.SeedReadingNull(3, "s3");

        // In one list: id=1 older (refused), id=2 newer (updated), id=3 stored NULL (refused), id=4 brand new (inserted).
        var discarded = await session.RecordReadingsDiscardOrdered([
            new ReadingInput(1, 5, "older"),
            new ReadingInput(2, 25, "newer"),
            new ReadingInput(3, 15, "vs-null"),
            new ReadingInput(4, 30, "brand-new"),
        ]);

        await Assert
            .That(discarded.Select(x => (x.Id, x.Val, x.Version)))
            .IsEquivalentTo([(2, "newer", 1), (4, "brand-new", 0)]);

        // Same mix with 'else keep' and 'order by row': returns all 4 in input order, stored rows untouched where refused.
        var keptOrdered = await session.RecordReadingsKeepOrdered([
            new ReadingInput(4, 10, "older-4"),
            new ReadingInput(3, 15, "vs-null-again"),
            new ReadingInput(1, 12, "newer-1"),
            new ReadingInput(5, 40, "fresh-5"),
        ]);

        await Assert
            .That(keptOrdered.Select(x => (x.Id, x.SeenAt, x.Val, x.Version)))
            .IsEquivalentTo([
                (4, 30, "brand-new", 0),
                (3, (int?)null, "s3", 0),
                (1, 12, "newer-1", 1),
                (5, 40, "fresh-5", 0),
            ]);

        // Unordered 'else keep' also returns all rows.
        var keptUnordered = await session.RecordReadingsKeep([
            new ReadingInput(1, 1, "stale-1"),
            new ReadingInput(6, 60, "fresh-6"),
        ]);

        await Assert
            .That(keptUnordered.OrderBy(x => x.Id).Select(x => (x.Id, x.Val, x.Version)))
            .IsEquivalentTo([(1, "newer-1", 1), (6, "fresh-6", 0)]);

        // FR-019: list without 'returning' returns affected-row count; a row that stayed is not counted.
        var writtenCount = await session.RecordReadingsDiscardCount([
            new ReadingInput(1, 1, "stale-uncounted"),
            new ReadingInput(6, 70, "updated-counted"),
            new ReadingInput(7, 10, "inserted-counted"),
        ]);

        await Assert.That(writtenCount).IsEqualTo(2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Duplicate_key_in_conditional_list_writes_nothing_and_fails_on_both_databases(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        // Seed stored row id=10 with seen_at=50.
        await session.RecordReadingDiscard(10, 50, "stored-10");

        // Trap 1: one new key twice where the condition refuses the second item (unordered, discard).
        await Assert
            .That(async () =>
                await session.RecordReadingsDiscard([
                    new ReadingInput(99, 10, "collateral"),
                    new ReadingInput(20, 30, "first"),
                    new ReadingInput(20, 10, "second-refused"),
                ])
            )
            .Throws<DuplicateKeyInListException>();

        // Trap 2: one stored key twice where the condition refuses BOTH items (unordered, discard).
        await Assert
            .That(async () =>
                await session.RecordReadingsDiscard([
                    new ReadingInput(98, 10, "collateral"),
                    new ReadingInput(10, 10, "refused-a"),
                    new ReadingInput(10, 20, "refused-b"),
                ])
            )
            .Throws<DuplicateKeyInListException>();

        // Trap 3: one stored key twice where 'if' refuses both, with 'else keep' and 'order by row'.
        await Assert
            .That(async () =>
                await session.RecordReadingsKeepOrdered([
                    new ReadingInput(97, 10, "collateral"),
                    new ReadingInput(10, 10, "refused-a"),
                    new ReadingInput(10, 20, "refused-b"),
                ])
            )
            .Throws<DuplicateKeyInListException>();

        // Trap 4: one new key twice with 'order by row' and 'else discard'.
        await Assert
            .That(async () =>
                await session.RecordReadingsDiscardOrdered([
                    new ReadingInput(96, 10, "collateral"),
                    new ReadingInput(21, 30, "first"),
                    new ReadingInput(21, 10, "second-refused"),
                ])
            )
            .Throws<DuplicateKeyInListException>();

        // Nothing was written: only the original seeded row id=10 exists, untouched.
        var all = await session.AllReadings().ToListAsync();

        await Assert.That(all.Count).IsEqualTo(1);
        await Assert.That(all[0].Id).IsEqualTo(10);
        await Assert.That(all[0].Val).IsEqualTo("stored-10");
        await Assert.That(all[0].Version).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task With_atomic_generated_key_and_contextual_keywords_work(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        // 'with' binding over conditional 'else keep' and over 'update ... matched by ... else insert'.
        var log1 = await session.RecordReadingAndLog(1, 10, "v1", 100, "created");
        var log2 = await session.RecordReadingAndLog(1, 5, "stale", 101, "kept");

        await Assert.That(log1.Reading.Id).IsEqualTo(1);
        await Assert.That(log2.Reading.Id).IsEqualTo(1);

        var note1 = await session.TouchPageAndNote(10, "/p1", 100, 200, "first");
        var note2 = await session.TouchPageAndNote(11, "/p1", 200, 201, "second");

        await Assert.That(note1.Page.Id).IsEqualTo(10);
        await Assert.That(note2.Page.Id).IsEqualTo(10);

        // 'atomic' combining both forms.
        var atomic1 = await session.AtomicVisitAndReading(20, "/atomic", 100, 2, 10, "a1");
        var atomic2 = await session.AtomicVisitAndReading(21, "/atomic", 200, 2, 5, "a-stale");

        await Assert.That(atomic1.Val).IsEqualTo("a1");
        await Assert.That(atomic2.Val).IsEqualTo("a1");

        // Generated key from both sides.
        var auto1 = await session.UpsertAutoTagInsert("tag-a", "first");
        var auto2 = await session.UpsertAutoTagInsert("tag-a", "second");
        var auto3 = await session.UpsertAutoTagUpdate("tag-a", "third");
        var auto4 = await session.UpsertAutoTagUpdate("tag-b", "fresh");

        await Assert.That(auto1.Id).IsGreaterThan(0L);
        await Assert.That(auto2.Id).IsEqualTo(auto1.Id);
        await Assert.That(auto2.Label).IsEqualTo("second");
        await Assert.That(auto3.Id).IsEqualTo(auto1.Id);
        await Assert.That(auto3.Label).IsEqualTo("third");
        await Assert.That(auto4.Id).IsNotEqualTo(auto1.Id);
        await Assert.That(auto4.Label).IsEqualTo("fresh");

        // Contextual keywords ('matched', 'same', 'except', 'keep', 'discard') as members & parameters.
        var kw1 = await session.UpsertKeywordRowInsert(1, "k1", "s1", "e1", 10, 1);
        var kw2 = await session.UpsertKeywordRowInsert(2, "k1", "s2", "e2", 5, 2);
        var kw3 = await session.UpsertKeywordRowInsert(3, "k1", "s3", "e3", 20, 3);
        var kw4 = await session.UpsertKeywordRowUpdate(4, "k1", "s4", "e4", 30, 4);

        await Assert.That(kw1.Same).IsEqualTo("s1");
        await Assert.That(kw2.Same).IsEqualTo("s1");
        await Assert.That(kw3.Same).IsEqualTo("s3");
        await Assert.That(kw3.Except).IsEqualTo("e1");
        await Assert.That(kw4.Id).IsEqualTo(1);
        await Assert.That(kw4.Same).IsEqualTo("s4");
        await Assert.That(kw4.Keep).IsEqualTo(30);
        await Assert.That(kw4.Discard).IsEqualTo(4);
    }

    [Test]
    public async Task PostgreSql_round_trips_are_counted_and_each_form_uses_one_trip()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var relay = StallingRelay.To(harness.ConnectionString);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            relay.Through(harness.ConnectionString)
        );

        await using var session = await factory.OpenSessionAsync();

        // Warm up the connection pool.
        await session.AllPages().ToListAsync();

        relay.CountTrips();
        await session.VisitPageInsert(1, "/trips", 10, null);
        await Assert.That(relay.Trips).IsEqualTo(1);

        relay.CountTrips();
        await session.VisitPageUpdate(2, "/trips", 20, "from-update");
        await Assert.That(relay.Trips).IsEqualTo(1);

        relay.CountTrips();
        await session.VisitPageUpdateCount(3, "/trips-new", 30);
        await Assert.That(relay.Trips).IsEqualTo(1);

        relay.CountTrips();
        await session.RecordReadingDiscard(1, 10, "r1");
        await Assert.That(relay.Trips).IsEqualTo(1);

        relay.CountTrips();
        await session.RecordReadingKeep(1, 5, "stale");
        await Assert.That(relay.Trips).IsEqualTo(1);

        relay.CountTrips();

        var list = await session.RecordReadingsKeepOrdered([
            new ReadingInput(1, 5, "stale"),
            new ReadingInput(2, 20, "fresh"),
        ]);

        await Assert.That(relay.Trips).IsEqualTo(1);

        await Assert
            .That(list.Select(x => (x.Id, x.Val)))
            .IsEquivalentTo([(1, "r1"), (2, "fresh")]);
    }

    [Test]
    public async Task Two_sessions_over_one_key_at_the_same_time_on_PostgreSQL()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        // 1. Explicit lock race: Tx A holds insert of '/race' open; Session B runs 'update ... matched by ... else insert'
        //    and blocks until Tx A commits, then atomically updates the row without duplicate-key error.
        await using (var connA = new NpgsqlConnection(harness.ConnectionString))
        {
            await connA.OpenAsync();
            await using var txA = await connA.BeginTransactionAsync();

            await using (
                var cmd = new NpgsqlCommand(
                    "INSERT INTO matched_by.page (id, path, first_visit, last_visit, visits, version) "
                        + "VALUES (100, '/race', 10, 10, 1, 0)",
                    connA,
                    txA
                )
            )
            {
                await cmd.ExecuteNonQueryAsync();
            }

            await using var sessionB = await harness.Factory.OpenSessionAsync();

            var taskB = Task.Run(async () =>
                await sessionB.VisitPageUpdate(101, "/race", 20, "from-B")
            );

            await Task.Delay(150);
            await Assert.That(taskB.IsCompleted).IsFalse();
            await txA.CommitAsync();

            var raced = await taskB;

            await Assert.That(raced.Id).IsEqualTo(100);
            await Assert.That(raced.Visits).IsEqualTo(2);
            await Assert.That(raced.LastVisit).IsEqualTo(20);
        }

        // 2. Simultaneous race with two sessions starting at the same barrier over a brand-new key.
        await using var s1 = await harness.Factory.OpenSessionAsync();
        await using var s2 = await harness.Factory.OpenSessionAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var t1 = Task.Run(async () =>
        {
            await gate.Task;
            return await s1.VisitPageUpdate(201, "/concurrent", 100, "s1");
        });

        var t2 = Task.Run(async () =>
        {
            await gate.Task;
            return await s2.VisitPageUpdate(202, "/concurrent", 200, "s2");
        });

        gate.SetResult();
        var results = await Task.WhenAll(t1, t2);

        await Assert.That(results[0].Id).IsEqualTo(results[1].Id);
        await Assert.That(results.Max(x => x.Visits)).IsEqualTo(2);
    }

    [Test]
    public async Task Two_sessions_over_one_key_at_the_same_time_on_SQLite()
    {
        await using var db = await SqliteFileDatabase.CreateAsync("Default Timeout=10");
        await using var s1 = await db.Factory.OpenSessionAsync();
        await using var s2 = await db.Factory.OpenSessionAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var t1 = Task.Run(async () =>
        {
            await gate.Task;
            return await s1.VisitPageUpdate(301, "/sqlite-race", 100, "s1");
        });

        var t2 = Task.Run(async () =>
        {
            await gate.Task;
            return await s2.VisitPageUpdate(302, "/sqlite-race", 200, "s2");
        });

        gate.SetResult();
        var results = await Task.WhenAll(t1, t2);

        await Assert.That(results[0].Id).IsEqualTo(results[1].Id);
        await Assert.That(results.Max(x => x.Visits)).IsEqualTo(2);
    }

    [Test]
    public async Task PostgreSql_policy_with_held_role_hides_row_and_requires_insert_and_update_rights()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        var heldRole = "goodb_mb_held_" + Guid.NewGuid().ToString("N")[..8];
        var updateOnlyRole = "goodb_mb_upd_" + Guid.NewGuid().ToString("N")[..8];

        await harness.ExecuteAsync(
            $"""
            CREATE ROLE "{heldRole}" LOGIN PASSWORD 'secret';
            GRANT USAGE ON SCHEMA matched_by TO "{heldRole}";
            GRANT SELECT, INSERT, UPDATE ON TABLE matched_by.vault_entry TO "{heldRole}";
            GRANT SELECT, INSERT, UPDATE ON TABLE matched_by.gated_vault TO "{heldRole}";

            CREATE ROLE "{updateOnlyRole}" LOGIN PASSWORD 'secret';
            GRANT USAGE ON SCHEMA matched_by TO "{updateOnlyRole}";
            GRANT SELECT, UPDATE ON TABLE matched_by.vault_entry TO "{updateOnlyRole}";
            """
        );

        var heldBuilder = new NpgsqlConnectionStringBuilder(harness.ConnectionString)
        {
            Username = heldRole,
            Password = "secret",
        };

        var updateOnlyBuilder = new NpgsqlConnectionStringBuilder(harness.ConnectionString)
        {
            Username = updateOnlyRole,
            Password = "secret",
        };

        await using var heldFactory = GoodbPostgres.CreateSessionFactory(
            heldBuilder.ConnectionString
        );

        await using var updateOnlyFactory = GoodbPostgres.CreateSessionFactory(
            updateOnlyBuilder.ConnectionString
        );

        // High-clearance session creates a secret entry that low-clearance cannot see.
        await using (
            var high = await heldFactory.OpenSessionAsync(
                new MatchedBySessionValues { Tenant = 1, Clearance = 10 }
            )
        )
        {
            var visible = await high.UpsertVaultInsertKeep(1, "top-secret", 10, "classified");
            await Assert.That(visible.Body).IsEqualTo("classified");

            var lowVisible = await high.UpsertVaultInsertKeep(2, "public-note", 1, "open");
            await Assert.That(lowVisible.Body).IsEqualTo("open");
        }

        // Role with UPDATE alone (no INSERT) is refused even on an existing visible row (FR-024 / Measured).
        await using (
            var updateOnly = await updateOnlyFactory.OpenSessionAsync(
                new MatchedBySessionValues { Tenant = 1, Clearance = 10 }
            )
        )
        {
            await Assert
                .That(async () =>
                    await updateOnly.UpsertVaultUpdate(2, "public-note", 1, "updated-no-insert")
                )
                .Throws<PostgresException>();
        }

        // Held role with low clearance can upsert its own visible row from both sides.
        await using var low = await heldFactory.OpenSessionAsync(
            new MatchedBySessionValues { Tenant = 1, Clearance = 1 }
        );

        var updatedOwn = await low.UpsertVaultUpdate(99, "public-note", 1, "edited-by-low");

        await Assert.That(updatedOwn.Id).IsEqualTo(2);
        await Assert.That(updatedOwn.Body).IsEqualTo("edited-by-low");

        // A row that the policy hides is never touched. Where the condition does not hold for it, PostgreSQL 16.16 refuses
        // the statement and 16.15 writes nothing, which Goodb then refuses: 'else keep' has no row to give.
        await using (var tx = await low.BeginTransactionAsync())
        {
            var refusal = await Assert
                .That(async () =>
                    await low.UpsertVaultInsertKeep(10, "top-secret", 1, "probe-keep")
                )
                .Throws<Exception>();

            var isRefused = refusal switch
            {
                PostgresException failure => failure.SqlState == "42501",
                InvalidOperationException => refusal.Message.Contains("neither inserted nor found"),
                _ => false,
            };

            await Assert.That(isRefused).IsTrue();

            await Assert.That(async () => await tx.CommitAsync()).Throws<Exception>();
        }

        var updateEx = await Assert
            .That(async () => await low.UpsertVaultUpdate(11, "top-secret", 1, "probe-update"))
            .Throws<PostgresException>();

        await Assert.That(updateEx!.SqlState).IsEqualTo("42501");

        // Verify hidden row stayed untouched.
        await using (
            var highCheck = await heldFactory.OpenSessionAsync(
                new MatchedBySessionValues { Tenant = 1, Clearance = 10 }
            )
        )
        {
            var all = await highCheck.AllVaultEntries().ToListAsync();
            var secret = all.Single(x => x.Name == "top-secret");

            await Assert.That(secret.Body).IsEqualTo("classified");
            await Assert.That(secret.Level).IsEqualTo(10);
        }

        // Goodb policy gate enforces BOTH insert and update role policies on both sides.
        var selInsRole = "goodb_mb_si_" + Guid.NewGuid().ToString("N")[..8];
        var selUpdRole = "goodb_mb_su_" + Guid.NewGuid().ToString("N")[..8];
        var allRole = "goodb_mb_all_" + Guid.NewGuid().ToString("N")[..8];

        await harness.ExecuteAsync(
            $"""
            CREATE ROLE "{selInsRole}" LOGIN PASSWORD 'secret' IN ROLE purge_select, purge_insert;
            GRANT USAGE ON SCHEMA matched_by TO "{selInsRole}";
            GRANT SELECT, INSERT, UPDATE ON TABLE matched_by.gated_vault TO "{selInsRole}";

            CREATE ROLE "{selUpdRole}" LOGIN PASSWORD 'secret' IN ROLE purge_select, purge_update;
            GRANT USAGE ON SCHEMA matched_by TO "{selUpdRole}";
            GRANT SELECT, INSERT, UPDATE ON TABLE matched_by.gated_vault TO "{selUpdRole}";

            CREATE ROLE "{allRole}" LOGIN PASSWORD 'secret' IN ROLE purge_select, purge_insert, purge_update;
            GRANT USAGE ON SCHEMA matched_by TO "{allRole}";
            GRANT SELECT, INSERT, UPDATE ON TABLE matched_by.gated_vault TO "{allRole}";
            """
        );

        await using (
            var selInsFactory = GoodbPostgres.CreateSessionFactory(
                new NpgsqlConnectionStringBuilder(harness.ConnectionString)
                {
                    Username = selInsRole,
                    Password = "secret",
                }.ConnectionString
            )
        )
        await using (var noUpdateRole = await selInsFactory.OpenSessionAsync())
        {
            await Assert
                .That(async () =>
                    await noUpdateRole.UpsertGatedVaultInsert(1, 1, "g1", 1, "missing-update-role")
                )
                .Throws<InvalidOperationException>();
        }

        await using (
            var selUpdFactory = GoodbPostgres.CreateSessionFactory(
                new NpgsqlConnectionStringBuilder(harness.ConnectionString)
                {
                    Username = selUpdRole,
                    Password = "secret",
                }.ConnectionString
            )
        )
        await using (var noInsertRole = await selUpdFactory.OpenSessionAsync())
        {
            await Assert
                .That(async () =>
                    await noInsertRole.UpsertGatedVaultUpdate(1, 1, "g1", 1, "missing-insert-role")
                )
                .Throws<InvalidOperationException>();
        }

        await using (
            var allFactory = GoodbPostgres.CreateSessionFactory(
                new NpgsqlConnectionStringBuilder(harness.ConnectionString)
                {
                    Username = allRole,
                    Password = "secret",
                }.ConnectionString
            )
        )
        await using (var allRights = await allFactory.OpenSessionAsync())
        {
            var g1 = await allRights.UpsertGatedVaultInsert(1, 1, "g1", 3, "ok-insert");
            var g2 = await allRights.UpsertGatedVaultUpdate(2, 1, "g1", 4, "ok-update");

            await Assert.That(g1.Body).IsEqualTo("ok-insert");
            await Assert.That(g2.Id).IsEqualTo(1);
            await Assert.That(g2.Body).IsEqualTo("ok-update");
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Parts_of_a_reference_in_matched_by_of_an_update_meet_one_row_and_insert_another(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddTeam(1, "red");
        await session.AddTeam(2, "blue");
        await session.AddSeat(1, 2);
        await session.AddSeat(2, 1);

        // The key is one part of a reference.
        await Assert.That((await session.TallyTeam(1, 1, 1.5m)).Amount).IsEqualTo(1.5m);
        await Assert.That((await session.TallyTeam(2, 1, 2m)).Amount).IsEqualTo(3.5m);
        await Assert.That((await session.TallyTeam(3, 2, 7m)).Amount).IsEqualTo(7m);

        // The key is that part and a member of the row.
        await Assert.That((await session.MarkTeam(1, 10, 1.5m)).Amount).IsEqualTo(1.5m);
        await Assert.That((await session.MarkTeam(1, 10, 2m)).Amount).IsEqualTo(3.5m);
        await Assert.That((await session.MarkTeam(2, 10, 7m)).Amount).IsEqualTo(7m);

        // The key is two parts of a reference, written in another order than declared.
        await Assert.That((await session.TallySeat(1, 1, 2, 1.5m)).Amount).IsEqualTo(1.5m);
        await Assert.That((await session.TallySeat(2, 1, 2, 2m)).Amount).IsEqualTo(3.5m);
        await Assert.That((await session.TallySeat(3, 2, 1, 7m)).Amount).IsEqualTo(7m);

        var teamTallies = new List<(int Id, int Team, decimal Amount)>();
        var teamMarks = new List<(int Team, int Id, decimal Amount)>();
        var seatTallies = new List<(int Id, int Zone, int Number, decimal Amount)>();

        await foreach (var row in session.AllTeamTallies())
        {
            teamTallies.Add((row.Id, row.TeamId, row.Amount));
        }

        await foreach (var row in session.AllTeamMarks())
        {
            teamMarks.Add((row.TeamId, row.Id, row.Amount));
        }

        await foreach (var row in session.AllSeatTallies())
        {
            seatTallies.Add((row.Id, row.Zone, row.Number, row.Amount));
        }

        await Assert.That(teamTallies).IsEquivalentTo([(1, 1, 3.5m), (3, 2, 7m)]);
        await Assert.That(teamMarks).IsEquivalentTo([(1, 10, 3.5m), (2, 10, 7m)]);
        await Assert.That(seatTallies).IsEquivalentTo([(1, 1, 2, 3.5m), (3, 2, 1, 7m)]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_key_with_one_part_of_a_reference_of_two_meets_the_row_of_that_part(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddSeat(1, 1);
        await session.AddSeat(1, 2);
        await session.AddSeat(2, 1);

        var inserted = await session.TallyZone(1, 1, 1, 1.5m);
        var updated = await session.TallyZone(2, 1, 2, 2m);
        var other = await session.TallyZone(3, 2, 1, 7m);

        await Assert
            .That((inserted.Id, inserted.Seat.Number, inserted.Amount))
            .IsEqualTo((1, 1, 1.5m));

        await Assert
            .That((updated.Id, updated.Seat.Number, updated.Amount))
            .IsEqualTo((1, 1, 3.5m));
        await Assert.That((other.Id, other.Seat.Number, other.Amount)).IsEqualTo((3, 1, 7m));
    }

    private static async Task<int> UpdateTriggerCountAsync(ProviderHarness harness, string provider)
    {
        if (provider == "postgres")
        {
            await using var conn = new NpgsqlConnection(harness.ConnectionString);
            await conn.OpenAsync();

            await using var cmd = new NpgsqlCommand(
                "SELECT count(*) FROM matched_by.update_audit",
                conn
            );

            return Convert.ToInt32(await cmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
        }

        await using var sqlite = new SqliteConnection(harness.ConnectionString);
        await sqlite.OpenAsync();

        await using var sqliteCmd = new SqliteCommand(
            "SELECT count(*) FROM matched_by_update_audit",
            sqlite
        );

        return Convert.ToInt32(await sqliteCmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }
}
