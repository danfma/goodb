using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Goodb.Providers.ConformanceTests.Schema.Queue;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

// Feature 059: what a query locks, as a second session of the same database finds it.
public sealed class RowLockConformanceTests
{
    internal const string LockNotAvailable = "55P03";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    // Four chores of one worker, the first two with two steps each.
    internal static async Task<ProviderHarness> SeededAsync(string provider = "postgres")
    {
        var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddWorker(1, "Ada");

        for (var id = 1; id <= 4; id++)
        {
            await session.AddChore(id, id * 10, 1);
        }

        await session.AddStep(1, 1, "wash");
        await session.AddStep(2, 1, "dry");
        await session.AddStep(3, 2, "fold");
        await session.AddStep(4, 2, "store");

        return harness;
    }

    private static async Task<List<T>> ListAsync<T>(IAsyncEnumerable<T> rows)
    {
        var list = new List<T>();

        await foreach (var row in rows)
        {
            list.Add(row);
        }

        return list;
    }

    // The SqlState that a lock of another session gives, or null when it is had. A unit that fails ends its
    // transaction, so each question is asked in one of its own.
    internal static async Task<string?> RefusalAsync<T>(
        ProviderHarness harness,
        Func<ISession, IAsyncEnumerable<T>> query
    )
    {
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();

        try
        {
            await ListAsync(query(session));

            return null;
        }
        catch (PostgresException exception)
        {
            return exception.SqlState;
        }
    }

    // Returns when a backend of the database waits for a lock.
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

                throw new InvalidOperationException("The call ended without having waited.");
            }

            await Task.Delay(20, deadline.Token);
        }
    }

    [Test]
    public async Task A_second_session_skips_the_rows_that_are_locked()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var second = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await using var other = await second.BeginTransactionAsync();

        var mine = await ListAsync(first.TakeChores(2));
        var theirs = await ListAsync(second.TakeChores(10));

        await Assert.That(mine.Select(x => x.Id)).IsEquivalentTo(Ids(1, 2));
        await Assert.That(theirs.Select(x => x.Id)).IsEquivalentTo(Ids(3, 4));
    }

    [Test]
    public async Task Nowait_fails_on_a_locked_row_with_55P03_and_the_transaction_cannot_commit()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await ListAsync(first.ChoreForUpdate(1));

        await using var second = await harness.Factory.OpenSessionAsync();
        await using var other = await second.BeginTransactionAsync();

        var refused = await Assert
            .That(async () => await ListAsync(second.ChoreForUpdate(1)))
            .Throws<PostgresException>();

        await Assert.That(refused!.SqlState).IsEqualTo(LockNotAvailable);

        await Assert
            .That(async () => await other.CommitAsync())
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task A_lock_waits_and_then_reads_the_row_as_it_was_committed()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await ListAsync(first.ChoreWaiting(1));

        await using var second = await harness.Factory.OpenSessionAsync();
        await using var other = await second.BeginTransactionAsync();
        var waiting = ListAsync(second.ChoreWaiting(1));

        await WaitUntilBlockedAsync(harness, waiting);
        await first.TakeChore(1, "first");
        await held.CommitAsync();

        var row = (await waiting.WaitAsync(Patience)).Single();

        await Assert.That(row.TakenBy).IsEqualTo("first");
    }

    // A collection beside the locked row is read as of the start of the statement, which the guide says.
    [Test]
    public async Task A_shape_with_a_collection_waits_for_its_row()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await ListAsync(first.ChoreWaiting(1));

        await using var second = await harness.Factory.OpenSessionAsync();
        await using var other = await second.BeginTransactionAsync();
        var waiting = ListAsync(second.ChoreWithStepsWaiting(1));

        await WaitUntilBlockedAsync(harness, waiting);
        await first.TakeChore(1, "first");
        await held.CommitAsync();

        var row = (await waiting.WaitAsync(Patience)).Single();

        await Assert.That(row.TakenBy).IsEqualTo("first");
        await Assert.That(row.Steps.Count).IsEqualTo(2);
    }

    // 435: the row of the query is locked, and the rows that its 'any' looks at are not.
    [Test]
    public async Task The_rows_that_any_looks_at_are_not_locked()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        var read = await ListAsync(first.ChoreWithStepLocked(1));

        await Assert.That(read.Select(x => x.Id)).IsEquivalentTo(Ids(1));
        await Assert.That(await RefusalAsync(harness, x => x.StepToUpdate(1))).IsNull();
        await Assert.That(await RefusalAsync(harness, x => x.WorkerForUpdate(1))).IsNull();

        await Assert
            .That(await RefusalAsync(harness, x => x.ChoreForNoKeyUpdate(1)))
            .IsEqualTo(LockNotAvailable);
    }

    // What the guide says of the wait: the row of the query is read again, and its condition holds of the new values.
    [Test]
    public async Task After_the_wait_the_row_of_the_query_is_read_again()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await ListAsync(first.ChoreWaiting(3));

        await using var second = await harness.Factory.OpenSessionAsync();
        await using var other = await second.BeginTransactionAsync();
        var waiting = ListAsync(second.ChoreWithoutStepsLocked(3));

        await WaitUntilBlockedAsync(harness, waiting);
        await first.TakeChore(3, "first");
        await held.CommitAsync();

        await Assert.That(await waiting.WaitAsync(Patience)).IsEmpty();
    }

    // And the rows of 'any' are not: a step that was added meanwhile is not seen.
    [Test]
    public async Task After_the_wait_a_row_that_was_added_is_not_seen_by_any()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await ListAsync(first.ChoreWaiting(3));

        await using var second = await harness.Factory.OpenSessionAsync();
        await using var other = await second.BeginTransactionAsync();
        var waiting = ListAsync(second.ChoreWithoutStepsLocked(3));

        await WaitUntilBlockedAsync(harness, waiting);
        await first.WeighChore(3, 99);
        await first.AddStep(10, 3, "iron");
        await held.CommitAsync();

        var row = (await waiting.WaitAsync(Patience)).Single();

        await Assert.That(row.Weight).IsEqualTo(99);
    }

    [Test]
    public async Task After_the_wait_a_row_that_was_deleted_is_still_seen_by_any()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await ListAsync(first.ChoreWaiting(1));

        await using var second = await harness.Factory.OpenSessionAsync();
        await using var other = await second.BeginTransactionAsync();
        var waiting = ListAsync(second.ChoreWithStepLocked(1));

        await WaitUntilBlockedAsync(harness, waiting);
        await first.WeighChore(1, 99);
        await first.DropStep(1);
        await first.DropStep(2);
        await held.CommitAsync();

        var row = (await waiting.WaitAsync(Patience)).Single();

        await Assert.That(row.Weight).IsEqualTo(99);
    }

    // A locked path read inside any, !any or all reads the locked row after waiting for another session.
    [Test]
    public async Task After_the_wait_any_reads_the_updated_row_of_a_locked_path()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await ListAsync(first.WorkerForUpdate(1));

        await using var second = await harness.Factory.OpenSessionAsync();
        await using var other = await second.BeginTransactionAsync();
        var waiting = ListAsync(second.ChoreMatchingWorkerNameLocked(1, "Ada"));

        await WaitUntilBlockedAsync(harness, waiting);
        await first.RenameWorker(1, "Grace");
        await held.CommitAsync();

        await Assert.That(await waiting.WaitAsync(Patience)).IsEmpty();
    }

    [Test]
    public async Task After_the_wait_negated_any_reads_the_updated_row_of_a_locked_path()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await ListAsync(first.WorkerForUpdate(1));

        await using var second = await harness.Factory.OpenSessionAsync();
        await using var other = await second.BeginTransactionAsync();
        var waiting = ListAsync(second.ChoreWithoutWorkerStepLocked(1, "Grace"));

        await WaitUntilBlockedAsync(harness, waiting);
        await first.RenameWorker(1, "Grace");
        await held.CommitAsync();

        await Assert.That(await waiting.WaitAsync(Patience)).IsEmpty();
    }

    [Test]
    public async Task After_the_wait_all_reads_the_updated_row_of_a_locked_path()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await ListAsync(first.WorkerForUpdate(1));

        await using var second = await harness.Factory.OpenSessionAsync();
        await using var other = await second.BeginTransactionAsync();
        var waiting = ListAsync(second.ChoreAllStepsDifferFromWorkerLocked(1, "Grace"));

        await WaitUntilBlockedAsync(harness, waiting);
        await first.RenameWorker(1, "Grace");
        await held.CommitAsync();

        await Assert.That(await waiting.WaitAsync(Patience)).IsEmpty();
    }

    [Test]
    public async Task After_the_wait_any_reads_the_updated_row_of_a_two_step_locked_path()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await ListAsync(first.WorkerForUpdate(1));

        await using var second = await harness.Factory.OpenSessionAsync();
        await using var other = await second.BeginTransactionAsync();
        var waiting = ListAsync(second.StepMatchingWorkerNameLocked(1, "Ada"));

        await WaitUntilBlockedAsync(harness, waiting);
        await first.RenameWorker(1, "Grace");
        await held.CommitAsync();

        await Assert.That(await waiting.WaitAsync(Patience)).IsEmpty();
    }

    // 'any' and 'all', one in another, over a list of ids, beside a 'join', a path, a page and an order.
    [Test]
    public async Task A_page_that_any_and_all_choose_locks_its_rows_and_their_workers()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var second = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await using var other = await second.BeginTransactionAsync();

        var mine = await ListAsync(first.ChoresByTheirSteps([1, 3], "rust", 1));
        var theirs = await ListAsync(second.ChoresByTheirSteps([1, 3], "rust", 5));

        await Assert.That(mine.Select(x => x.Id)).IsEquivalentTo(Ids(1));
        await Assert.That(mine[0].Steps.Count).IsEqualTo(2);
        await Assert.That(theirs.Select(x => x.Id)).IsEquivalentTo(Ids(2));
        await Assert.That(await RefusalAsync(harness, x => x.StepToUpdate(3))).IsNull();

        await Assert
            .That(await RefusalAsync(harness, x => x.WorkerForUpdate(1)))
            .IsEqualTo(LockNotAvailable);
    }

    [Test]
    public async Task Any_of_a_view_locks_the_rows_of_the_query_alone()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await first.AddStep(10, 3, "rust");
        await using var held = await first.BeginTransactionAsync();

        var read = await ListAsync(first.ChoresWithRustySteps());

        await Assert.That(read.Select(x => x.Id)).IsEquivalentTo(Ids(3));
        await Assert.That(await RefusalAsync(harness, x => x.StepToUpdate(10))).IsNull();
        await Assert.That(await RefusalAsync(harness, x => x.ChoreForUpdate(1))).IsNull();

        await Assert
            .That(await RefusalAsync(harness, x => x.ChoreForNoKeyUpdate(3)))
            .IsEqualTo(LockNotAvailable);
    }

    // SQLite has no row lock, whatever the conditions of the query ask.
    [Test]
    public async Task SQLite_refuses_a_lock_of_a_query_that_asks_any()
    {
        await using var harness = await SeededAsync("sqlite");
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();

        await Assert
            .That(async () => await ListAsync(session.ChoreWithStepLocked(1)))
            .Throws<NotSupportedException>();

        await Assert
            .That(async () => await ListAsync(session.ChoreMatchingWorkerNameLocked(1, "Ada")))
            .Throws<NotSupportedException>();

        await Assert
            .That(async () => await ListAsync(session.ChoreWithoutWorkerStepLocked(1, "Grace")))
            .Throws<NotSupportedException>();

        await Assert
            .That(async () =>
                await ListAsync(session.ChoreAllStepsDifferFromWorkerLocked(1, "Grace"))
            )
            .Throws<NotSupportedException>();

        await Assert
            .That(async () => await ListAsync(session.StepMatchingWorkerNameLocked(1, "Ada")))
            .Throws<NotSupportedException>();
    }

    [Test]
    public async Task For_share_lets_another_read_with_a_share_and_keeps_writers_out()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await ListAsync(first.ChoreForShare(1));

        await Assert.That(await RefusalAsync(harness, x => x.ChoreForShare(1))).IsNull();

        await Assert
            .That(await RefusalAsync(harness, x => x.ChoreForNoKeyUpdate(1)))
            .IsEqualTo(LockNotAvailable);
    }

    [Test]
    public async Task For_key_share_lets_a_plain_update_pass_and_keeps_a_delete_out()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await ListAsync(first.ChoreForKeyShare(1));

        await using var second = await harness.Factory.OpenSessionAsync();
        var updated = await second.WeighChore(1, 99).AsTask().WaitAsync(Patience);

        await Assert.That(updated).IsEqualTo(1);

        await Assert
            .That(await RefusalAsync(harness, x => x.ChoreForUpdate(1)))
            .IsEqualTo(LockNotAvailable);
    }

    [Test]
    public async Task For_no_key_update_lets_another_session_refer_to_the_row()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await ListAsync(first.ChoreForNoKeyUpdate(1));

        await using var second = await harness.Factory.OpenSessionAsync();

        await second.AddStep(10, 1, "iron").AsTask().WaitAsync(Patience);

        await Assert
            .That(await RefusalAsync(harness, x => x.ChoreForNoKeyUpdate(1)))
            .IsEqualTo(LockNotAvailable);
    }

    [Test]
    public async Task For_update_makes_another_session_wait_that_refers_to_the_row()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await ListAsync(first.ChoreForUpdate(1));

        await using var second = await harness.Factory.OpenSessionAsync();
        var referring = second.AddStep(10, 1, "iron").AsTask();

        await WaitUntilBlockedAsync(harness, referring);
        await held.CommitAsync();
        await referring.WaitAsync(Patience);
    }

    [Test]
    public async Task Two_workers_take_two_jobs_of_one_owner_at_the_same_time()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var second = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await using var other = await second.BeginTransactionAsync();

        var mine = await ListAsync(first.TakeChoresOfWorkers(1));
        var theirs = await ListAsync(second.TakeChoresOfWorkers(1));

        await Assert.That(mine.Select(x => x.Id)).IsEquivalentTo(Ids(1));
        await Assert.That(theirs.Select(x => x.Id)).IsEquivalentTo(Ids(2));
    }

    [Test]
    public async Task The_jobs_of_an_owner_that_is_locked_to_be_deleted_are_passed_over()
    {
        await using var harness = await SeededAsync();
        await using var seeding = await harness.Factory.OpenSessionAsync();
        await seeding.AddWorker(2, "Bob");
        await seeding.AddChore(5, 50, 2);

        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await ListAsync(first.WorkerForUpdate(1));

        await using var second = await harness.Factory.OpenSessionAsync();
        await using var other = await second.BeginTransactionAsync();

        var plain = await ListAsync(second.TakeChoresOfWorkers(1));
        var shaped = await ListAsync(second.TakeChoresWithSteps(1));

        await Assert.That(plain.Select(x => x.Id)).IsEquivalentTo(Ids(5));
        await Assert.That(shaped.Select(x => x.Id)).IsEquivalentTo(Ids(5));
        await Assert.That(shaped[0].Worker.Name).IsEqualTo("Bob");
    }

    // Which the guide says: the lines lock in their order, and what is locked stays so.
    [Test]
    public async Task A_row_that_a_later_lock_passes_over_stays_locked_by_the_earlier_one()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await ListAsync(first.WorkerForUpdate(1));

        await using var second = await harness.Factory.OpenSessionAsync();
        await using var other = await second.BeginTransactionAsync();

        await Assert.That(await ListAsync(second.TakeChoresOfWorkers(1))).IsEmpty();

        await Assert
            .That(await RefusalAsync(harness, x => x.ChoreForNoKeyUpdate(1)))
            .IsEqualTo(LockNotAvailable);
    }

    [Test]
    public async Task A_row_that_refers_to_a_job_locked_to_update_is_written_without_waiting()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await ListAsync(first.TakeChoresOfWorkers(1));

        await using var second = await harness.Factory.OpenSessionAsync();
        await second.AddStep(10, 1, "iron").AsTask().WaitAsync(Patience);
        await second.AddChore(10, 1, 1).AsTask().WaitAsync(Patience);

        await Assert
            .That(await RefusalAsync(harness, x => x.ChoreForNoKeyUpdate(1)))
            .IsEqualTo(LockNotAvailable);
    }

    [Test]
    public async Task A_path_of_two_references_locks_its_last_row_alone()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        var read = await ListAsync(first.WorkerOfStepKept(1));

        await Assert.That(read.Single().Name).IsEqualTo("Ada");
        await Assert.That(await RefusalAsync(harness, x => x.StepForUpdate(1))).IsNull();
        await Assert.That(await RefusalAsync(harness, x => x.ChoreForUpdate(1))).IsNull();

        await Assert
            .That(await RefusalAsync(harness, x => x.WorkerForUpdate(1)))
            .IsEqualTo(LockNotAvailable);
    }

    // What is read of a row that a path locks is that of the locked row, and not of the start of the statement.
    [Test]
    public async Task What_is_read_of_a_row_that_a_path_locks_is_as_it_was_committed()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await ListAsync(first.WorkerForUpdate(1));

        await using var second = await harness.Factory.OpenSessionAsync();
        await using var other = await second.BeginTransactionAsync();
        var waiting = ListAsync(second.ChoreKeptWithWorkerWaiting(1));

        await WaitUntilBlockedAsync(harness, waiting);
        await first.RenameWorker(1, "Grace");
        await held.CommitAsync();

        var row = (await waiting.WaitAsync(Patience)).Single();

        await Assert.That(row.Name).IsEqualTo("Grace");
    }

    // The reference that a 'join' follows is the row of that 'join' (120), so both names read what is locked.
    [Test]
    public async Task A_path_that_a_join_follows_locks_and_reads_the_row_of_the_join()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await ListAsync(first.WorkerForUpdate(1));

        await using var second = await harness.Factory.OpenSessionAsync();
        await using var other = await second.BeginTransactionAsync();
        var waiting = ListAsync(second.ChoreWithJoinedWorkerWaiting(1));

        await WaitUntilBlockedAsync(harness, waiting);
        await first.RenameWorker(1, "Grace");
        await held.CommitAsync();

        var row = (await waiting.WaitAsync(Patience)).Single();

        await Assert.That(row.Name).IsEqualTo("Grace");
        await Assert.That(row.ByPath).IsEqualTo("Grace");
    }

    [Test]
    public async Task Two_workers_take_two_jobs_whose_owner_a_join_reads()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var second = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await using var other = await second.BeginTransactionAsync();

        var mine = await ListAsync(first.ChoresWithJoinedWorker(1));
        var theirs = await ListAsync(second.ChoresWithJoinedWorker(1));

        await Assert.That(mine.Select(x => x.Id)).IsEquivalentTo(Ids(1));
        await Assert.That(mine[0].Worker.Name).IsEqualTo("Ada");
        await Assert.That(mine[0].Steps.Count).IsEqualTo(2);
        await Assert.That(theirs.Select(x => x.Id)).IsEquivalentTo(Ids(2));

        await Assert
            .That(await RefusalAsync(harness, x => x.WorkerForUpdate(1)))
            .IsEqualTo(LockNotAvailable);
    }

    [Test]
    public async Task The_rows_that_joins_and_navigations_read_are_not_locked()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await ListAsync(first.WorkerOfChore(1));

        await Assert.That(await RefusalAsync(harness, x => x.WorkerForUpdate(1))).IsNull();

        await Assert
            .That(await RefusalAsync(harness, x => x.ChoreForUpdate(1)))
            .IsEqualTo(LockNotAvailable);
    }

    [Test]
    public async Task Of_locks_the_joined_row_instead()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await ListAsync(first.WorkerOfChoreLocked(1));

        await Assert.That(await RefusalAsync(harness, x => x.ChoreForUpdate(1))).IsNull();

        await Assert
            .That(await RefusalAsync(harness, x => x.WorkerForUpdate(1)))
            .IsEqualTo(LockNotAvailable);
    }

    [Test]
    public async Task Of_locks_each_row_that_it_names()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();
        await ListAsync(first.ChoreAndWorkerLocked(1));

        await Assert
            .That(await RefusalAsync(harness, x => x.ChoreForUpdate(1)))
            .IsEqualTo(LockNotAvailable);

        await Assert
            .That(await RefusalAsync(harness, x => x.WorkerForUpdate(1)))
            .IsEqualTo(LockNotAvailable);
    }

    [Test]
    public async Task A_page_with_collections_locks_the_rows_of_the_page_and_no_collection()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();

        var page = await ListAsync(first.ChorePageWithSteps(2));

        await Assert.That(page.Select(x => x.Id)).IsEquivalentTo(Ids(1, 2));
        await Assert.That(page[0].Steps.Count).IsEqualTo(2);

        foreach (var locked in Ids(1, 2))
        {
            await Assert
                .That(await RefusalAsync(harness, x => x.ChoreForUpdate(locked)))
                .IsEqualTo(LockNotAvailable);
        }

        foreach (var free in Ids(3, 4))
        {
            await Assert.That(await RefusalAsync(harness, x => x.ChoreForUpdate(free))).IsNull();
        }

        await Assert.That(await RefusalAsync(harness, x => x.StepForUpdate(1))).IsNull();

        await using var second = await harness.Factory.OpenSessionAsync();
        await using var other = await second.BeginTransactionAsync();
        var next = await ListAsync(second.ChorePageWithSteps(2));

        await Assert.That(next.Select(x => x.Id)).IsEquivalentTo(Ids(3, 4));
    }

    // Why a query with 'skip' takes no lock (ORM491): the database locks what OFFSET passes over.
    [Test]
    public async Task PostgreSQL_locks_the_rows_that_an_offset_passes_over()
    {
        await using var harness = await SeededAsync();
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();

        await using var command = new NpgsqlCommand(
            "SELECT id FROM queue.chore ORDER BY id LIMIT 1 OFFSET 1 FOR UPDATE",
            connection,
            transaction
        );

        await Assert.That(await command.ExecuteScalarAsync()).IsEqualTo((object)2);

        await Assert
            .That(await RefusalAsync(harness, x => x.ChoreForUpdate(1)))
            .IsEqualTo(LockNotAvailable);
    }

    [Test]
    public async Task A_clause_that_a_value_leaves_out_keeps_the_lock()
    {
        await using var harness = await SeededAsync();
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var held = await first.BeginTransactionAsync();

        var heavy = await ListAsync(first.ChoresHeavier(25));

        await using var second = await harness.Factory.OpenSessionAsync();
        await using var other = await second.BeginTransactionAsync();
        var rest = await ListAsync(second.ChoresHeavier(null));

        await Assert.That(heavy.Select(x => x.Id)).IsEquivalentTo(Ids(3, 4));
        await Assert.That(rest.Select(x => x.Id)).IsEquivalentTo(Ids(1, 2));
    }

    [Test]
    public async Task Two_workers_of_a_queue_take_no_chore_twice()
    {
        const int Count = 60;

        await using var harness = await SeededAsync();

        await using (var session = await harness.Factory.OpenSessionAsync())
        {
            for (var id = 5; id <= Count; id++)
            {
                await session.AddChore(id, id, 1);
            }
        }

        // Each waits for the other with its first chore still locked, so that the two do overlap.
        using var bothHold = new Barrier(2);

        async Task<List<int>> WorkAsync(string name)
        {
            var taken = new List<int>();
            await using var session = await harness.Factory.OpenSessionAsync();

            while (true)
            {
                await using var transaction = await session.BeginTransactionAsync();
                var chores = await ListAsync(session.TakeChores(1));

                if (taken.Count == 0)
                {
                    bothHold.SignalAndWait(Patience);
                }

                if (chores.Count == 0)
                {
                    return taken;
                }

                await session.TakeChore(chores[0].Id, name);
                await transaction.CommitAsync();
                taken.Add(chores[0].Id);
            }
        }

        var workers = await Task.WhenAll(
            Task.Run(() => WorkAsync("one")),
            Task.Run(() => WorkAsync("two"))
        );

        var all = workers.SelectMany(x => x).ToList();

        await Assert.That(all.Count).IsEqualTo(Count);
        await Assert.That(all.Distinct().Count()).IsEqualTo(Count);
        await Assert.That(workers[0]).IsNotEmpty();
        await Assert.That(workers[1]).IsNotEmpty();
    }

    [Test]
    public async Task Outside_a_transaction_the_method_throws_and_sends_nothing()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        var log = new RecordedLog();

        await using var factory = GoodbPostgres.CreateSessionFactory(
            harness.ConnectionString,
            log.ForPostgreSql()
        );

        await using var session = await factory.OpenSessionAsync();

        // Each form of result: the entity, one value, a shape with a collection, named values.
        await Assert.That(() => session.TakeChores(1)).Throws<InvalidOperationException>();
        await Assert.That(() => session.ChoresHeavier(null)).Throws<InvalidOperationException>();
        await Assert.That(() => session.ChorePageWithSteps(1)).Throws<InvalidOperationException>();
        await Assert.That(() => session.WorkerOfChore(1)).Throws<InvalidOperationException>();

        await Assert.That(log.Entries).IsEmpty();
    }

    [Test]
    public async Task A_stream_read_after_its_transaction_throws_and_locks_nothing()
    {
        await using var harness = await SeededAsync();
        await using var session = await harness.Factory.OpenSessionAsync();
        var transaction = await session.BeginTransactionAsync();
        var rows = session.TakeChores(1);
        await transaction.CommitAsync();

        await Assert.That(async () => await ListAsync(rows)).Throws<InvalidOperationException>();
        await Assert.That(await RefusalAsync(harness, x => x.ChoreForUpdate(1))).IsNull();
    }

    [Test]
    public async Task A_transaction_that_is_joined_holds_the_lock()
    {
        await using var harness = await SeededAsync();
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();
        await using var joined = await session.JoinOrBeginTransactionAsync();

        await ListAsync(session.ChoreForUpdate(1));
        await joined.CommitAsync();

        await Assert
            .That(await RefusalAsync(harness, x => x.ChoreForUpdate(1)))
            .IsEqualTo(LockNotAvailable);
    }

    [Test]
    public async Task SQLite_refuses_every_strength()
    {
        await using var harness = await SeededAsync("sqlite");
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();

        await Assert.That(() => session.ChoreForUpdate(1)).Throws<NotSupportedException>();
        await Assert.That(() => session.ChoreForNoKeyUpdate(1)).Throws<NotSupportedException>();
        await Assert.That(() => session.ChoreForShare(1)).Throws<NotSupportedException>();
        await Assert.That(() => session.ChoreForKeyShare(1)).Throws<NotSupportedException>();
        await Assert.That(await ListAsync(session.Chores())).Count().IsEqualTo(4);
    }

    [Test]
    public async Task A_lock_gives_the_rows_that_also_pass_the_policies_of_update()
    {
        await using var school = await IsolatedSchool.CreateAsync();
        await school.SeedAsync();

        // Stands for a policy of the database that lets a row be read and not written.
        await school.ExecuteAsOwnerAsync(
            "CREATE POLICY frozen ON isolation.pupil AS RESTRICTIVE FOR UPDATE USING (id <> 1)"
        );

        await using var session = await school.OpenAsync(IsolatedSchool.North);
        await using var transaction = await session.BeginTransactionAsync();

        await Assert.That(await ListAsync(session.IsolatedPupils())).Count().IsEqualTo(1);
        await Assert.That(await ListAsync(session.IsolatedPupilsLocked())).IsEmpty();
        await Assert.That(await ListAsync(session.IsolatedPupilsShared())).IsEmpty();
    }

    [Test]
    public async Task Any_under_a_lock_sees_only_the_rows_of_its_tenant()
    {
        await using var school = await IsolatedSchool.CreateAsync();
        await school.SeedAsync();

        // A restrictive FOR UPDATE policy on mark must not block an 'any' that only reads marks.
        await school.ExecuteAsOwnerAsync(
            "CREATE POLICY frozen_mark ON isolation.mark AS RESTRICTIVE FOR UPDATE USING (false)"
        );

        await using (var north = await school.OpenAsync(IsolatedSchool.North))
        await using (var held = await north.BeginTransactionAsync())
        {
            var rows = await ListAsync(north.IsolatedPupilsWhenAnyMarkLocked(8));

            await Assert.That(rows.Select(x => x.Id)).IsEquivalentTo(Ids(1));
        }

        await using (var south = await school.OpenAsync(IsolatedSchool.South))
        await using (var held = await south.BeginTransactionAsync())
        {
            var rows = await ListAsync(south.IsolatedPupilsWhenAnyMarkLocked(8));

            await Assert.That(rows.Select(x => x.Id)).IsEquivalentTo(Ids(101));
        }
    }

    [Test]
    public async Task All_over_an_empty_or_nullable_set_and_empty_list_parameter_lock_the_matching_rows()
    {
        await using var harness = await SeededAsync();

        await using (var session = await harness.Factory.OpenSessionAsync())
        await using (var held = await session.BeginTransactionAsync())
        {
            var matching = await ListAsync(session.ChoresWithAllStepsMatching("wash"));

            await Assert.That(matching.Select(x => x.Id)).IsEquivalentTo(Ids(3, 4));
            await Assert.That(await RefusalAsync(harness, x => x.ChoreForUpdate(1))).IsNull();
            await Assert.That(await RefusalAsync(harness, x => x.ChoreForUpdate(2))).IsNull();

            await Assert
                .That(await RefusalAsync(harness, x => x.ChoreForUpdate(3)))
                .IsEqualTo(LockNotAvailable);

            await Assert
                .That(await RefusalAsync(harness, x => x.ChoreForUpdate(4)))
                .IsEqualTo(LockNotAvailable);
        }

        await using (var session = await harness.Factory.OpenSessionAsync())
        await using (var held = await session.BeginTransactionAsync())
        {
            var empty = await ListAsync(session.ChoresByTheirSteps([], "rust", 5));

            await Assert.That(empty).IsEmpty();
            await Assert.That(await RefusalAsync(harness, x => x.WorkerForUpdate(1))).IsNull();
        }

        await using (var seeding = await harness.Factory.OpenSessionAsync())
        {
            await seeding.AddWorker(2, "Grace");
            await seeding.AddWorker(3, "Linus");
            await seeding.AddChore(5, 50, 3);
            await seeding.TakeChore(5, "ops");
        }

        await using (var session = await harness.Factory.OpenSessionAsync())
        await using (var held = await session.BeginTransactionAsync())
        {
            var workers = await ListAsync(session.WorkersWithAllChoresTaken("ops"));

            await Assert.That(workers.Select(x => x.Id)).IsEquivalentTo(Ids(2, 3));
            await Assert.That(await RefusalAsync(harness, x => x.WorkerForUpdate(1))).IsNull();

            await Assert
                .That(await RefusalAsync(harness, x => x.WorkerForUpdate(2)))
                .IsEqualTo(LockNotAvailable);

            await Assert
                .That(await RefusalAsync(harness, x => x.WorkerForUpdate(3)))
                .IsEqualTo(LockNotAvailable);
        }
    }

    private static int[] Ids(params int[] ids) => ids;
}
