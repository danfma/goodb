using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Goodb.Providers.ConformanceTests.Schema.JobQueue;
using Goodb.Providers.ConformanceTests.Schema.Purge;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Real-database conformance for bounded <c>update … order by … take … skip locked</c> on PostgreSQL and SQLite.
/// </summary>
public sealed class BoundedUpdateConformanceTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Take_and_order_by_claim_bounded_rows_on_both_databases(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddJob(1, "ready", 30);
        await session.AddJob(2, "ready", 10);
        await session.AddJob(3, "ready", 20);
        await session.AddJob(4, "done", 5);

        // Returns a list even for take 1, choosing by order by.
        var first = await session.ClaimOneJob("w1");

        await Assert.That(first).Count().IsEqualTo(1);
        await Assert.That(first[0].Id).IsEqualTo(2);
        await Assert.That(first[0].Status).IsEqualTo("running");
        await Assert.That(first[0].Worker).IsEqualTo("w1");
        // @concurrency member is incremented on update.
        await Assert.That(first[0].Version).IsEqualTo(1);

        // Without returning, returns the affected count.
        var count = await session.ClaimJobsCount(1, "w2");

        await Assert.That(count).IsEqualTo(1);

        // Remaining ready row is job 1 (run_at 30); asking for 5 claims only the 1 available row.
        var rest = await session.ClaimJobsWaiting(5, "w3");

        await Assert.That(rest).Count().IsEqualTo(1);
        await Assert.That(rest[0].Id).IsEqualTo(1);
        await Assert.That(rest[0].Version).IsEqualTo(1);

        // No row at all: empty list with returning, 0 without returning.
        var noneList = await session.ClaimJobsWaiting(5, "w4");
        var noneCount = await session.ClaimJobsCount(5, "w4");

        await Assert.That(noneList).IsEmpty();
        await Assert.That(noneCount).IsEqualTo(0);

        var all = await session.ListJobs();

        await Assert.That(all.Single(x => x.Id == 3).Worker).IsEqualTo("w2");
        await Assert.That(all.Single(x => x.Id == 3).Version).IsEqualTo(1);
        await Assert.That(all.Single(x => x.Id == 4).Status).IsEqualTo("done");
        await Assert.That(all.Single(x => x.Id == 4).Version).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Composite_primary_key_joins_chosen_rows_on_every_part(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddShardJob("a", 1, "ready", 10);
        await session.AddShardJob("a", 2, "ready", 50);
        await session.AddShardJob("b", 1, "ready", 50);
        await session.AddShardJob("b", 2, "ready", 20);

        var claimed = await session.ClaimShardJobs(2, "worker-1");

        await Assert.That(claimed).Count().IsEqualTo(2);

        await Assert
            .That(claimed.Select(x => (x.Shard, x.Seq)).OrderBy(x => x).ToList())
            .IsEquivalentTo([("a", 2), ("b", 1)]);

        var all = await session.ListShardJobs();

        await Assert.That(all.Count(x => x.Status == "running")).IsEqualTo(2);
        await Assert.That(all.Count(x => x.Status == "ready")).IsEqualTo(2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Bounded_update_works_inside_with_and_as_terminal_command(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddJob(1, "ready", 10);
        await session.AddJob(2, "ready", 20);
        await session.AddJob(3, "ready", 30);

        // As a with-bound preceding command returning count.
        var audit = await session.ClaimAndAudit(100, 2, "batch-1");

        await Assert.That(audit.Id).IsEqualTo(100);
        await Assert.That(audit.Claimed).IsEqualTo(2);

        // As the terminal command of an atomic block returning a list.
        var claimed = await session.AuditAndClaim(101, 5, "batch-2");

        await Assert.That(claimed).Count().IsEqualTo(1);
        await Assert.That(claimed[0].Id).IsEqualTo(3);

        var audits = await session.ListAudits();

        await Assert.That(audits).Count().IsEqualTo(2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Negative_take_throws_before_sending_anything(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(async () => await session.ClaimJobsWaiting(-1, "w1"))
            .Throws<ArgumentOutOfRangeException>();

        await Assert
            .That(async () => await session.ClaimJobsCount(-1, "w1"))
            .Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    public async Task Skip_locked_throws_NotSupportedException_on_Sqlite()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddJob(1, "ready", 10);

        await Assert
            .That(async () => await session.ClaimJobsSkipLocked(1, "w1"))
            .Throws<NotSupportedException>();

        await Assert
            .That(async () => await session.ClaimJobsCountSkipLocked(1, "w1"))
            .Throws<NotSupportedException>();

        // Nothing was modified before the refusal.
        var jobs = await session.ListJobs();

        await Assert.That(jobs[0].Status).IsEqualTo("ready");
    }

    [Test]
    public async Task Concurrent_consumers_on_PostgreSql_take_each_row_once_and_at_most_take()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        await using (var seed = await harness.Factory.OpenSessionAsync())
        {
            for (var i = 1; i <= 30; i++)
            {
                await seed.AddJob(i, "ready", i);
            }
        }

        const int consumers = 6;
        const int batchSize = 2;

        using var barrier = new Barrier(consumers);
        var perConsumer = new List<int>[consumers];

        var tasks = Enumerable
            .Range(0, consumers)
            .Select(index =>
                Task.Run(async () =>
                {
                    var taken = new List<int>();
                    await using var session = await harness.Factory.OpenSessionAsync();
                    barrier.SignalAndWait();

                    while (true)
                    {
                        var batch = await session.ClaimJobsSkipLocked(batchSize, $"w-{index}");

                        await Assert.That(batch.Count).IsLessThanOrEqualTo(batchSize);

                        if (batch.Count == 0)
                        {
                            break;
                        }

                        taken.AddRange(batch.Select(x => x.Id));
                    }

                    perConsumer[index] = taken;
                })
            )
            .ToArray();

        await Task.WhenAll(tasks);

        var allClaimed = perConsumer.SelectMany(x => x).ToList();

        await Assert.That(allClaimed).Count().IsEqualTo(30);
        await Assert.That(allClaimed.Distinct().Count()).IsEqualTo(30);

        await using var check = await harness.Factory.OpenSessionAsync();
        var finalJobs = await check.ListJobs();

        await Assert.That(finalJobs.All(x => x.Status == "running")).IsTrue();
        await Assert.That(finalJobs.All(x => x.Version == 1)).IsTrue();
    }

    [Test]
    public async Task Held_row_is_skipped_with_skip_locked_and_waited_for_without_it_on_PostgreSql()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        await using (var seed = await harness.Factory.OpenSessionAsync())
        {
            await seed.AddJob(1, "ready", 10);
            await seed.AddJob(2, "ready", 20);
            await seed.AddJob(3, "ready", 30);
        }

        await using var holder = await harness.Factory.OpenSessionAsync();
        await using var holdTx = await holder.BeginTransactionAsync();

        // Hold an exclusive lock on job 1 without committing yet.
        await holder.HoldJob(1, "ready");

        // With skip locked: job 1 is passed over, job 2 is claimed immediately outside any transaction.
        await using (var skipper = await harness.Factory.OpenSessionAsync())
        {
            var skipped = await skipper.ClaimJobsSkipLocked(1, "skipper");

            await Assert.That(skipped).Count().IsEqualTo(1);
            await Assert.That(skipped[0].Id).IsEqualTo(2);
        }

        // Without skip locked: waits for the transaction holding job 1.
        var waiterTask = Task.Run(async () =>
        {
            await using var waiter = await harness.Factory.OpenSessionAsync();

            return await waiter.ClaimJobsWaiting(1, "waiter");
        });

        await WaitUntilBlockedAsync(harness, waiterTask);

        // Holder changes job 1 so it no longer matches WHERE status = 'ready', then commits.
        await holder.HoldJob(1, "done");
        await holdTx.CommitAsync();

        // Waiter wakes up, leaves job 1 untouched as "done", and claims job 3 instead.
        var waited = await waiterTask;

        await Assert.That(waited).Count().IsEqualTo(1);
        await Assert.That(waited[0].Id).IsEqualTo(3);

        await using var check = await harness.Factory.OpenSessionAsync();
        var jobs = await check.ListJobs();

        await Assert.That(jobs.Single(x => x.Id == 1).Status).IsEqualTo("done");
        await Assert.That(jobs.Single(x => x.Id == 1).Worker).IsNull();
        await Assert.That(jobs.Single(x => x.Id == 2).Worker).IsEqualTo("skipper");
        await Assert.That(jobs.Single(x => x.Id == 3).Worker).IsEqualTo("waiter");

        // When the holder keeps the row matching WHERE and commits, a waiter claims that very row.
        await check.AddJob(4, "ready", 40);

        await using var holder2 = await harness.Factory.OpenSessionAsync();
        await using var holdTx2 = await holder2.BeginTransactionAsync();
        await holder2.HoldJob(4, "ready");

        var waiter2Task = Task.Run(async () =>
        {
            await using var waiter2 = await harness.Factory.OpenSessionAsync();

            return await waiter2.ClaimJobsWaiting(1, "waiter-2");
        });

        await WaitUntilBlockedAsync(harness, waiter2Task);
        await holdTx2.CommitAsync();

        var waited2 = await waiter2Task;

        await Assert.That(waited2).Count().IsEqualTo(1);
        await Assert.That(waited2[0].Id).IsEqualTo(4);
        await Assert.That(waited2[0].Worker).IsEqualTo("waiter-2");
    }

    [Test]
    public async Task Policy_hides_other_tenants_and_role_needs_both_select_and_update_on_PostgreSql()
    {
        await using var database = await PurgeDatabase.CreateAsync();

        // Tenant policy hides South's note (101) when running as North.
        var tenantConnection = await database.RoleAsync([]);
        var tenantFactory = database.Factory(tenantConnection);

        await using (
            var northSession = await tenantFactory.OpenSessionAsync(
                PurgeDatabase.ValuesOf(PurgeDatabase.North)
            )
        )
        {
            var claimed = await northSession.PurgeClaimNotes(5);

            await Assert.That(claimed).IsEquivalentTo([1]);
        }

        // South's note is untouched.
        var southBody = await database.RowsAsOwnerAsync(
            "SELECT body FROM purge.note WHERE id = 101"
        );

        await Assert.That(southBody).IsEquivalentTo(["south"]);

        // Role with only SELECT is refused before running (lacks UPDATE policy).
        var selectOnly = database.Factory(await database.RoleAsync(["purge_select"]));

        await using (var session = await selectOnly.OpenSessionAsync())
        {
            await Assert
                .That(async () => await session.PurgeClaimNotes(1))
                .Throws<InvalidOperationException>();
        }

        // Role with only UPDATE is refused before running (lacks SELECT policy).
        var updateOnly = database.Factory(await database.RoleAsync(["purge_update"]));

        await using (var session = await updateOnly.OpenSessionAsync())
        {
            await Assert
                .That(async () => await session.PurgeClaimNotesCount(1))
                .Throws<InvalidOperationException>();
        }

        // Role with both SELECT and UPDATE succeeds and claims South's note.
        var both = database.Factory(await database.RoleAsync(["purge_select", "purge_update"]));

        await using (var session = await both.OpenSessionAsync())
        {
            var claimed = await session.PurgeClaimNotes(5);

            await Assert.That(claimed).IsEquivalentTo([101]);
        }
    }

    private static async Task WaitUntilBlockedAsync(ProviderHarness harness, Task waiting)
    {
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity "
                + "WHERE datname = current_database() AND wait_event_type = 'Lock'",
            connection
        );

        using var deadline = new CancellationTokenSource(Patience);

        while ((long)(await command.ExecuteScalarAsync(deadline.Token))! == 0)
        {
            if (waiting.IsCompleted)
            {
                await waiting;

                throw new InvalidOperationException(
                    "The waiting update finished without blocking."
                );
            }

            await Task.Delay(25, deadline.Token);
        }
    }
}
