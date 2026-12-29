using System.Data;
using System.Data.Common;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Atomics;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Measures and proves deferred <c>RELEASE SAVEPOINT</c> for <c>atomic(mode: "checkpoint")</c> on PostgreSQL:
/// inside a session-owned transaction, <c>RELEASE</c> travels with the next statement or is released by <c>COMMIT</c>;
/// over an application-owned connection (051), <c>RELEASE</c> stays eager because external statements, savepoints,
/// readers, and session disposal cannot see deferred Goodb state.
/// </summary>
public sealed class DeferredCheckpointReleaseTests
{
    [Test]
    public async Task Checkpoint_release_travels_with_next_statement_or_is_released_by_commit()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var relay = StallingRelay.To(harness.ConnectionString);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            relay.Through(harness.ConnectionString)
        );

        await using var session = await factory.OpenSessionAsync();
        await session.Labels().ToListAsync();

        // Case A: checkpoint followed directly by COMMIT — RELEASE never takes its own round trip.
        await using (var tx = await session.BeginTransactionAsync())
        {
            await session.AddEntry(new Label("open-a"));

            relay.CountTrips();
            await session.CheckpointAlone(new Label("a1"), new Label("a2"));
            var checkpointOnly = relay.Trips;
            var checkpointWire = relay.SentText;

            relay.CountTrips();
            await tx.CommitAsync();
            var commitAfterCheckpoint = relay.Trips;
            var commitWire = relay.SentText;

            await Assert.That((checkpointOnly, commitAfterCheckpoint)).IsEqualTo((1, 1));
            await Assert.That(checkpointWire).Contains("SAVEPOINT goodb_unit_");
            await Assert.That(checkpointWire).DoesNotContain("RELEASE SAVEPOINT");
            await Assert.That(commitWire).DoesNotContain("RELEASE SAVEPOINT");
        }

        // Case B: checkpoint followed by another statement, then two consecutive checkpoints, then COMMIT.
        await using (var tx = await session.BeginTransactionAsync())
        {
            await session.AddEntry(new Label("open-b"));

            relay.CountTrips();
            await session.CheckpointAlone(new Label("b1"), new Label("b2"));
            var firstCheckpoint = relay.Trips;

            relay.CountTrips();
            await session.AddEntry(new Label("between"));
            var nextStatement = relay.Trips;
            var nextWire = relay.SentText;

            relay.CountTrips();
            await session.CheckpointAlone(new Label("b3"), new Label("b4"));
            await session.CheckpointAlone(new Label("b5"), new Label("b6"));
            var twoConsecutive = relay.Trips;
            var consecutiveWire = relay.SentText;

            await tx.CommitAsync();

            await Assert
                .That((firstCheckpoint, nextStatement, twoConsecutive))
                .IsEqualTo((1, 1, 2));

            await Assert.That(nextWire).Contains("RELEASE SAVEPOINT goodb_unit_");

            await Assert
                .That(CountOccurrences(consecutiveWire, "RELEASE SAVEPOINT goodb_unit_"))
                .IsEqualTo(1);
        }

        await Assert
            .That(await KeptAsync(harness))
            .IsEqualTo("a1,a2,b1,b2,b3,b4,b5,b6,between,open-a,open-b");
    }

    [Test]
    public async Task Many_consecutive_checkpoints_release_each_previous_savepoint_on_the_wire()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var relay = StallingRelay.To(harness.ConnectionString);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            relay.Through(harness.ConnectionString)
        );

        await using var session = await factory.OpenSessionAsync();
        await session.Labels().ToListAsync();

        await using var tx = await session.BeginTransactionAsync();
        await session.AddEntry(new Label("seed"));

        // More than PostgreSQL's 64-entry PGPROC_MAX_CACHED_SUBXIDS cache.
        const int count = 70;
        relay.CountTrips();

        for (var i = 0; i < count; i++)
        {
            await session.CheckpointAlone(new Label($"m-{i:D2}-a"), new Label($"m-{i:D2}-b"));
        }

        var trips = relay.Trips;
        var releases = CountOccurrences(relay.SentText, "RELEASE SAVEPOINT goodb_unit_");
        await tx.CommitAsync();

        await Assert.That(trips).IsEqualTo(count);
        await Assert.That(releases).IsEqualTo(count - 1);

        await using var verify = await harness.Factory.OpenSessionAsync();
        var rows = await verify.Labels().ToListAsync();

        await Assert.That(rows.Count).IsEqualTo((count * 2) + 1);
    }

    // Scenario 1a: a statement fails in PostgreSQL after a checkpoint whose RELEASE was deferred.
    [Test]
    public async Task Statement_failing_after_deferred_release_forbids_commit_and_undoes_all()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await SeedAsync(harness, "taken");

        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var tx = await session.BeginTransactionAsync())
        {
            await session.CheckpointAlone(new Label("c1"), new Label("c2"));

            await Assert
                .That(async () => await session.AddEntry(new Label("taken")))
                .Throws<DbException>();

            await Assert
                .That(async () => await tx.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("taken");
    }

    // Scenario 1b: a second checkpoint fails after the first deferred its RELEASE — only the second rolls back.
    [Test]
    public async Task Second_checkpoint_failing_after_deferred_release_keeps_first_checkpoint()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await SeedAsync(harness, "taken");

        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var tx = await session.BeginTransactionAsync())
        {
            await session.CheckpointAlone(new Label("first-a"), new Label("first-b"));

            await Assert
                .That(async () =>
                    await session.CheckpointAlone(new Label("second-a"), new Label("taken"))
                )
                .Throws<DbException>();

            await session.AddEntry(new Label("after"));
            await tx.CommitAsync();
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("after,first-a,first-b,taken");
    }

    // Scenario 1c: a converter fails after the statement carrying the deferred RELEASE ran.
    [Test]
    public async Task Converter_failure_after_deferred_release_leaves_transaction_cleanly_rolled_back()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var tx = await session.BeginTransactionAsync())
        {
            await session.CheckpointAlone(new Label("c1"), new Label("c2"));

            await Assert
                .That(async () => await session.AddEntry(new Label("unreadable")))
                .Throws<FormatException>();

            await Assert
                .That(async () => await tx.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("");
    }

    // Scenario 1d: parameter binding fails before any I/O on the first statement inside a checkpoint —
    // the unsent SAVEPOINT is never marked sent, so rolling back the checkpoint does NOT hit 3B001 and the
    // outer transaction stays committable.
    [Test]
    public async Task Parameter_binding_failure_inside_checkpoint_does_not_poison_outer_transaction()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var tx = await session.BeginTransactionAsync())
        {
            await session.AddEntry(new Label("before"));

            await using (var cp = await session.BeginCheckpointAsync())
            {
                await Assert
                    .That(async () => await session.AddEntry(new Label("unwritable")))
                    .Throws<FormatException>();

                await cp.RollbackAsync();
            }

            await session.AddEntry(new Label("after"));
            await tx.CommitAsync();
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("after,before");
    }

    // Scenario 1e: parameter binding fails before I/O after a deferred RELEASE — the pending RELEASE is preserved
    // and still travels on the wire with the next statement that reaches PostgreSQL.
    [Test]
    public async Task Parameter_binding_failure_after_deferred_release_preserves_pending_release()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var relay = StallingRelay.To(harness.ConnectionString);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            relay.Through(harness.ConnectionString)
        );

        await using var session = await factory.OpenSessionAsync();
        await session.Labels().ToListAsync();

        await using (var tx = await session.BeginTransactionAsync())
        {
            await session.CheckpointAlone(new Label("kept-a"), new Label("kept-b"));

            await using (var cp = await session.BeginCheckpointAsync())
            {
                await Assert
                    .That(async () => await session.AddEntry(new Label("unwritable")))
                    .Throws<FormatException>();

                await cp.RollbackAsync();
            }

            relay.CountTrips();
            await session.AddEntry(new Label("after"));
            var wire = relay.SentText;
            var trips = relay.Trips;
            await tx.CommitAsync();

            await Assert.That(trips).IsEqualTo(1);
            await Assert.That(wire).Contains("RELEASE SAVEPOINT goodb_unit_");
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("after,kept-a,kept-b");
    }

    // Scenario 2a: outer application checkpoint rolled back after inner checkpoint deferred its RELEASE.
    [Test]
    public async Task Outer_checkpoint_rollback_drops_inner_deferred_release_without_3B001()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var tx = await session.BeginTransactionAsync())
        {
            await session.AddEntry(new Label("root"));

            await using (var outer = await session.BeginCheckpointAsync())
            {
                await session.AddEntry(new Label("outer-work"));
                await session.CheckpointAlone(new Label("inner-a"), new Label("inner-b"));
                await outer.RollbackAsync();
            }

            await session.AddEntry(new Label("after"));
            await tx.CommitAsync();
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("after,root");
    }

    // Scenario 2b: outer application checkpoint committed after inner checkpoint deferred its RELEASE.
    [Test]
    public async Task Outer_checkpoint_commit_subsumes_inner_deferred_release_without_3B001()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var tx = await session.BeginTransactionAsync())
        {
            await using (var outer = await session.BeginCheckpointAsync())
            {
                await session.AddEntry(new Label("outer-work"));
                await session.CheckpointAlone(new Label("inner-a"), new Label("inner-b"));
                await outer.CommitAsync();
            }

            await session.AddEntry(new Label("after"));
            await tx.CommitAsync();
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("after,inner-a,inner-b,outer-work");
    }

    // Scenario 2c: committing an outer checkpoint before rolling back an inner one still fails with 3B001.
    [Test]
    public async Task Misordered_outer_commit_before_inner_rollback_still_fails()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var tx = await session.BeginTransactionAsync())
        {
            var outer = await session.BeginCheckpointAsync();
            await session.AddEntry(new Label("outer-work"));

            var inner = await session.BeginCheckpointAsync();
            await session.AddEntry(new Label("inner-work"));

            await outer.CommitAsync();

            var failure = await Assert
                .That(async () => await inner.RollbackAsync())
                .Throws<PostgresException>();

            await Assert.That(failure!.SqlState).IsEqualTo("3B001");
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("");
    }

    // Scenario 2d: committing an outer checkpoint before committing an inner one (sent or unsent) fails with 3B001.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Misordered_outer_commit_before_inner_commit_throws_3B001(bool writeInside)
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var tx = await session.BeginTransactionAsync())
        {
            var outer = await session.BeginCheckpointAsync();

            if (writeInside)
            {
                await session.AddEntry(new Label("outer-work"));
            }

            var inner = await session.BeginCheckpointAsync();

            if (writeInside)
            {
                await session.AddEntry(new Label("inner-work"));
            }

            await outer.CommitAsync();

            var failure = await Assert
                .That(async () => await inner.CommitAsync())
                .Throws<PostgresException>();

            await Assert.That(failure!.SqlState).IsEqualTo("3B001");
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("");
    }

    // Scenario 2e: rolling back an outer checkpoint before rolling back an unsent inner one fails with 3B001.
    [Test]
    public async Task Misordered_outer_rollback_before_unsent_inner_rollback_throws_3B001()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var tx = await session.BeginTransactionAsync())
        {
            var outer = await session.BeginCheckpointAsync();
            await session.AddEntry(new Label("outer-work"));

            var inner = await session.BeginCheckpointAsync();
            await outer.RollbackAsync();

            var failure = await Assert
                .That(async () => await inner.RollbackAsync())
                .Throws<PostgresException>();

            await Assert.That(failure!.SqlState).IsEqualTo("3B001");
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("");
    }

    // Scenario 2f: rolling back a sent outer checkpoint before committing a sent inner one throws 3B001 immediately.
    [Test]
    public async Task Outer_rollback_followed_by_sent_inner_commit_throws_3B001()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var tx = await session.BeginTransactionAsync())
        {
            var outer = await session.BeginCheckpointAsync();
            await session.AddEntry(new Label("outer-work"));

            var inner = await session.BeginCheckpointAsync();
            await session.AddEntry(new Label("inner-work"));

            await outer.RollbackAsync();

            var failure = await Assert
                .That(async () => await inner.CommitAsync())
                .Throws<PostgresException>();

            await Assert.That(failure!.SqlState).IsEqualTo("3B001");
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("");
    }

    // Scenario 2g: committing a sent outer checkpoint, flushing its RELEASE via another statement, and then
    // committing the sent inner checkpoint still throws 3B001 immediately.
    [Test]
    public async Task Outer_commit_flushed_by_statement_followed_by_sent_inner_commit_throws_3B001()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var tx = await session.BeginTransactionAsync())
        {
            var outer = await session.BeginCheckpointAsync();
            await session.AddEntry(new Label("outer-work"));

            var inner = await session.BeginCheckpointAsync();
            await session.AddEntry(new Label("inner-work"));

            await outer.CommitAsync();
            await session.AddEntry(new Label("flushes-outer-release"));

            var failure = await Assert
                .That(async () => await inner.CommitAsync())
                .Throws<PostgresException>();

            await Assert.That(failure!.SqlState).IsEqualTo("3B001");
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("");
    }

    // Scenario 2h: an empty sequential checkpoint opened and committed right after a prior checkpoint's pending
    // RELEASE cancels itself in memory in 0 round trips and keeps the prior pending RELEASE intact.
    [Test]
    public async Task Empty_sequential_checkpoint_after_pending_release_takes_zero_round_trips()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var relay = StallingRelay.To(harness.ConnectionString);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            relay.Through(harness.ConnectionString)
        );

        await using var session = await factory.OpenSessionAsync();
        await session.Labels().ToListAsync();

        await using (var tx = await session.BeginTransactionAsync())
        {
            await session.CheckpointAlone(new Label("s1"), new Label("s2"));

            relay.CountTrips();

            await using (var empty = await session.BeginCheckpointAsync())
            {
                await empty.CommitAsync();
            }

            var emptyTrips = relay.Trips;

            relay.CountTrips();
            await session.AddEntry(new Label("after"));
            var nextTrips = relay.Trips;
            var nextWire = relay.SentText;
            await tx.CommitAsync();

            await Assert.That((emptyTrips, nextTrips)).IsEqualTo((0, 1));
            await Assert.That(nextWire).Contains("RELEASE SAVEPOINT goodb_unit_");
            await Assert.That(nextWire).DoesNotContain("SAVEPOINT goodb_unit_2");
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("after,s1,s2");
    }

    // Warm PolicyCheck cache: once policed tables are cached, SAVEPOINT and deferred RELEASE still travel with the
    // statements over RLS-policed tables with no extra round trip.
    [Test]
    public async Task Warm_policy_cache_keeps_checkpoint_savepoint_and_release_in_single_round_trip()
    {
        await using var school = await IsolatedSchool.CreateAsync();
        await using var relay = StallingRelay.To(school.ApplicationConnection);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            relay.Through(school.ApplicationConnection)
        );

        await using var session = await factory.OpenSessionAsync(
            IsolatedSchool.ValuesOf(IsolatedSchool.North)
        );

        // Warm PolicyCheck._held for isolation.lesson.
        await session.IsolatedAddLesson(1, "warmup");

        await using (var tx = await session.BeginTransactionAsync())
        {
            await session.IsolatedAddLesson(2, "open");

            relay.CountTrips();

            await using (var cp = await session.BeginCheckpointAsync())
            {
                await session.IsolatedAddLesson(3, "inside");
                await cp.CommitAsync();
            }

            var checkpointTrips = relay.Trips;
            var checkpointWire = relay.SentText;

            relay.CountTrips();
            await session.IsolatedAddLesson(4, "after");
            var nextTrips = relay.Trips;
            var nextWire = relay.SentText;

            await tx.CommitAsync();

            await Assert.That((checkpointTrips, nextTrips)).IsEqualTo((1, 1));
            await Assert.That(checkpointWire).Contains("SAVEPOINT goodb_unit_");
            await Assert.That(checkpointWire).DoesNotContain("RELEASE SAVEPOINT");
            await Assert.That(nextWire).Contains("RELEASE SAVEPOINT goodb_unit_");
        }
    }

    // Superseded inner rollback inside a newer checkpoint must not cancel the newer checkpoint's SAVEPOINT,
    // so the newer checkpoint can still recover the transaction from the 3B001 failure.
    [Test]
    public async Task Superseded_inner_rollback_inside_later_checkpoint_allows_later_checkpoint_to_recover()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var tx = await session.BeginTransactionAsync())
        {
            var outer = await session.BeginCheckpointAsync();
            await session.AddEntry(new Label("outer-work"));

            var inner = await session.BeginCheckpointAsync();
            await session.AddEntry(new Label("inner-work"));

            await outer.CommitAsync();

            await using (var later = await session.BeginCheckpointAsync())
            {
                var failure = await Assert
                    .That(async () => await inner.RollbackAsync())
                    .Throws<PostgresException>();

                await Assert.That(failure!.SqlState).IsEqualTo("3B001");
                await later.RollbackAsync();
            }

            await session.AddEntry(new Label("recovered"));
            await tx.CommitAsync();
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("inner-work,outer-work,recovered");
    }

    // Cold PolicyCheck cache: when a checkpoint's first statement triggers an uncached RLS catalog lookup,
    // the deferred SAVEPOINT is flushed before the catalog query so the checkpoint can roll back cleanly.
    [Test]
    public async Task Cold_policy_check_flushes_pending_savepoint_before_catalog_query()
    {
        await using var school = await IsolatedSchool.CreateAsync();
        await using var relay = StallingRelay.To(school.ApplicationConnection);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            relay.Through(school.ApplicationConnection)
        );

        await using var session = await factory.OpenSessionAsync(
            IsolatedSchool.ValuesOf(IsolatedSchool.North)
        );

        await using (var tx = await session.BeginTransactionAsync())
        {
            await session.IsolatedAddPupil(1, "before", 10);

            // Drop the policy on isolation.lesson so the cold catalog lookup fails inside the checkpoint.
            await school.ExecuteAsOwnerAsync("DROP POLICY lesson_policy ON isolation.lesson");

            relay.CountTrips();

            await using (var cp = await session.BeginCheckpointAsync())
            {
                await Assert
                    .That(async () => await session.IsolatedAddLesson(1, "blocked"))
                    .Throws<InvalidOperationException>();

                await cp.RollbackAsync();
            }

            await Assert.That(relay.SentText).Contains("SAVEPOINT goodb_unit_");
            await session.IsolatedAddPupil(2, "after", 20);
            await tx.CommitAsync();
        }

        var pupils = await school.RowsAsOwnerAsync("SELECT id FROM isolation.pupil ORDER BY id");

        await Assert.That(pupils).IsEquivalentTo(["1", "2"]);
    }

    // LockSchemaAsync must carry any pending deferred checkpoint preamble so SAVEPOINT/RELEASE ordering holds.
    [Test]
    public async Task LockSchemaAsync_flushes_pending_checkpoint_preamble()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var relay = StallingRelay.To(harness.ConnectionString);

        await using var dataSource = GoodbPostgres.CreateDataSource(
            relay.Through(harness.ConnectionString)
        );

        await using var db = await dataSource.OpenAsync();
        await db.BeginAsync();

        var cp = await db.SetCheckpointAsync();

        await db.ExecuteAsync(
            new Goodb.Abstractions.Providers.AdmittedStatement(
                new Goodb.Abstractions.Querying.PreparedStatement("SELECT 1")
            )
        );

        await cp.ReleaseAsync();

        relay.CountTrips();
        await db.LockSchemaAsync();
        var lockTrips = relay.Trips;
        var lockWire = relay.SentText;
        await db.CommitAsync();

        await Assert.That(lockTrips).IsEqualTo(1);
        await Assert.That(lockWire).Contains("RELEASE SAVEPOINT goodb_unit_");
        await Assert.That(lockWire).Contains("pg_advisory_xact_lock");
    }

    // Scenario 3: disposing a factory session after a deferred RELEASE rolls back cleanly with no stray state.
    [Test]
    public async Task Disposing_session_with_pending_release_rolls_back_cleanly()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        await using (var session = await harness.Factory.OpenSessionAsync())
        {
            _ = await session.BeginTransactionAsync();
            await session.CheckpointAlone(new Label("lost-a"), new Label("lost-b"));
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("");
    }

    // Scenario 4a: streaming query (open NpgsqlDataReader) carries the deferred RELEASE in one round trip.
    [Test]
    public async Task Streaming_reader_carries_deferred_release_and_allows_early_stop()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var relay = StallingRelay.To(harness.ConnectionString);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            relay.Through(harness.ConnectionString)
        );

        await using var session = await factory.OpenSessionAsync();
        await session.Labels().ToListAsync();

        await using (var tx = await session.BeginTransactionAsync())
        {
            await session.CheckpointAlone(new Label("s1"), new Label("s2"));

            relay.CountTrips();
            var first = await FirstLabelAsync(session.Labels());
            var readTrips = relay.Trips;
            var readWire = relay.SentText;
            await tx.CommitAsync();

            await Assert.That(first).IsEqualTo("s1");
            await Assert.That(readTrips).IsEqualTo(1);
            await Assert.That(readWire).Contains("RELEASE SAVEPOINT goodb_unit_");
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("s1,s2");
    }

    // Scenario 4b: opening or committing a checkpoint while a streaming reader is paused is refused.
    [Test]
    public async Task Checkpoint_operations_are_refused_while_streaming_reader_is_open()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await SeedAsync(harness, "row-1");
        await SeedAsync(harness, "row-2");

        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var tx = await session.BeginTransactionAsync())
        {
            var cp = await session.BeginCheckpointAsync();
            await session.AddEntry(new Label("inside"));

            await using var enumerator = session.Labels().GetAsyncEnumerator();
            await Assert.That(await enumerator.MoveNextAsync()).IsTrue();

            await Assert
                .That(async () => await session.BeginCheckpointAsync())
                .Throws<InvalidOperationException>();

            await Assert
                .That(async () => await cp.CommitAsync())
                .Throws<InvalidOperationException>();

            await enumerator.DisposeAsync();
            await cp.DisposeAsync();
        }
    }

    // Scenario 5 + 2 + 1 (051-existing-connection): caller owns savepoints and failing SQL outside Goodb.
    // Because RELEASE stays eager when callers is not null, releasing or rolling back an outer application
    // savepoint after Goodb's checkpoint does NOT poison the next Goodb call with 3B001.
    [Test]
    [Arguments("RELEASE SAVEPOINT app_sp", "after,c1,c2")]
    [Arguments("ROLLBACK TO SAVEPOINT app_sp", "after")]
    public async Task Existing_connection_keeps_release_eager_across_application_savepoints(
        string appAction,
        string expectedKept
    )
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();
        await using var session = GoodbPostgres.CreateSession(connection, tx);

        await ExecuteSqlAsync(connection, tx, "SAVEPOINT app_sp");
        await session.CheckpointAlone(new Label("c1"), new Label("c2"));

        if (appAction.StartsWith("ROLLBACK", StringComparison.Ordinal))
        {
            // Simulate a failing application statement recovered via app_sp (Scenario 1 + 2 + 5).
            await Assert
                .That(async () => await ExecuteSqlAsync(connection, tx, "SELECT 1 / 0"))
                .Throws<PostgresException>();
        }

        await ExecuteSqlAsync(connection, tx, appAction);

        // If Goodb had deferred RELEASE SAVEPOINT goodb_unit_N, this call would fail with 3B001
        // and abort tx (25P02).
        await session.AddEntry(new Label("after"));
        await tx.CommitAsync();

        await Assert.That(await KeptAsync(harness)).IsEqualTo(expectedKept);
    }

    // Scenario 5 + 4 + 3 (051-existing-connection): disposing the session while a caller reader is open
    // succeeds with zero I/O because RELEASE already ran eagerly.
    [Test]
    public async Task Existing_connection_session_disposes_cleanly_while_caller_reader_is_open()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();
        var session = GoodbPostgres.CreateSession(connection, tx);

        await session.CheckpointAlone(new Label("r1"), new Label("r2"));

        await using (var cmd = new NpgsqlCommand("SELECT generate_series(1, 2)", connection, tx))
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            await Assert.That(await reader.ReadAsync()).IsTrue();
            await session.DisposeAsync();
            await Assert.That(await reader.ReadAsync()).IsTrue();
        }

        await tx.CommitAsync();
        await Assert.That(connection.State).IsEqualTo(ConnectionState.Open);
        await Assert.That(await KeptAsync(harness)).IsEqualTo("r1,r2");
    }

    // Scenario 5 (051-existing-connection): when nothing follows through Goodb, the savepoint is already released
    // and leaves no open subtransaction on the caller's transaction.
    [Test]
    public async Task Existing_connection_leaves_no_open_savepoint_when_nothing_follows_through_Goodb()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();

        await using (var session = GoodbPostgres.CreateSession(connection, tx))
        {
            await session.CheckpointAlone(new Label("e1"), new Label("e2"));
        }

        // Probe whether goodb_unit_1 is still alive on tx; if it were deferred and unreleased,
        // RELEASE SAVEPOINT goodb_unit_1 would succeed instead of throwing 3B001.
        await ExecuteSqlAsync(connection, tx, "SAVEPOINT probe");

        var probeError = await Assert
            .That(async () =>
                await ExecuteSqlAsync(connection, tx, "RELEASE SAVEPOINT goodb_unit_1")
            )
            .Throws<PostgresException>();

        await Assert.That(probeError!.SqlState).IsEqualTo("3B001");
        await ExecuteSqlAsync(connection, tx, "ROLLBACK TO SAVEPOINT probe");
        await ExecuteSqlAsync(connection, tx, "RELEASE SAVEPOINT probe");

        await tx.CommitAsync();
        await Assert.That(await KeptAsync(harness)).IsEqualTo("e1,e2");
    }

    // Scenario 5 (051-existing-connection, FR-004 without caller tx): CreateSession(connection) also keeps
    // RELEASE eager because the caller still holds the NpgsqlConnection and can run raw SQL / savepoints on it.
    [Test]
    public async Task Existing_connection_without_caller_transaction_also_keeps_release_eager()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync();
        await using var session = GoodbPostgres.CreateSession(connection);
        await using var tx = await session.BeginTransactionAsync();

        await ExecuteSqlAsync(connection, tx: null, "SAVEPOINT app_sp");
        await session.CheckpointAlone(new Label("u1"), new Label("u2"));
        await ExecuteSqlAsync(connection, tx: null, "RELEASE SAVEPOINT app_sp");

        await session.AddEntry(new Label("after"));
        await tx.CommitAsync();

        await Assert.That(await KeptAsync(harness)).IsEqualTo("after,u1,u2");
    }

    private static async Task<string?> FirstLabelAsync(IAsyncEnumerable<LabelsResult> rows)
    {
        await foreach (var row in rows)
        {
            return row.Label.Text;
        }

        return null;
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;

        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private static async Task SeedAsync(ProviderHarness harness, string label)
    {
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddEntry(new Label(label));
    }

    private static async Task<string> KeptAsync(ProviderHarness harness)
    {
        await using var session = await harness.Factory.OpenSessionAsync();
        var labels = await session.Labels().ToListAsync();

        return string.Join(",", labels.Select(x => x.Label.Text).Order(StringComparer.Ordinal));
    }

    private static async Task ExecuteSqlAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? tx,
        string sql
    )
    {
        await using var command = new NpgsqlCommand(sql, connection, tx);
        await command.ExecuteNonQueryAsync();
    }
}
