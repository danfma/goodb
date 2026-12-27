using System.Data.Common;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence;
using Goodb.Core.Persistence.Logging;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Batches;
using Microsoft.Data.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using Tenancy = Goodb.Providers.ConformanceTests.Schema.Tenancy;

namespace Goodb.Providers.ConformanceTests;

/// <summary>The statements of a <c>with</c> block that go in one batch (053) do what they did one by one.</summary>
public sealed class BatchedMutationConformanceTests
{
    [Test]
    public async Task A_parent_with_two_children_takes_one_round_trip_on_PostgreSQL()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var relay = StallingRelay.To(harness.ConnectionString);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            relay.Through(harness.ConnectionString)
        );

        await using var session = await factory.OpenSessionAsync();
        await session.Parents().ToListAsync();
        relay.CountTrips();

        await session.AddFamily(
            Guid.NewGuid(),
            "ada",
            Guid.NewGuid(),
            "one",
            Guid.NewGuid(),
            "two"
        );

        // The statements of the block in one trip, and its COMMIT after their answers were read (070).
        await Assert.That(relay.Trips).IsEqualTo(2);
    }

    [Test]
    public async Task A_batch_stores_the_rows_and_gives_the_result_on_both()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            var id = Guid.NewGuid();
            var second = Guid.NewGuid();

            var made = await session.AddFamily(id, "ada", Guid.NewGuid(), "one", second, "two");

            var toy = await session.AddFamilyOfNames(
                Guid.NewGuid(),
                "bo",
                Guid.NewGuid(),
                Guid.NewGuid()
            );

            var children = await session.ChildrenOf(id).ToListAsync();

            return
            [
                made.Id == second ? "second" : "other",
                made.Label,
                toy.Label,
                string.Join(",", children.Select(x => x.Label)),
                await StateAsync(session),
            ];
        });

        await Assert.That(string.Join("|", postgres)).IsEqualTo("second|two|bo|one,two|ada:2,bo:1");

        await Assert.That(sqlite.SequenceEqual(postgres)).IsTrue();
    }

    [Test]
    public async Task The_children_of_one_batch_are_made_at_one_time_on_PostgreSQL()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        var id = Guid.NewGuid();

        await session.AddFamily(id, "ada", Guid.NewGuid(), "one", Guid.NewGuid(), "two");
        var children = await session.ChildrenOf(id).ToListAsync();

        await Assert.That(children[0].Made).IsEqualTo(children[1].Made);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_failure_of_any_statement_keeps_nothing_and_names_the_constraint(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var taken = Guid.NewGuid();
        var child = Guid.NewGuid();
        await session.AddFamilyOfNames(taken, "taken", child, Guid.NewGuid());
        await SeedToyAsync(harness, provider, "freed", child);
        var before = await StateAsync(session);

        // The first statement, one in the middle, and the last.
        var first = await FailureOf(() =>
            session
                .AddFamily(Guid.NewGuid(), "taken", Guid.NewGuid(), "a", Guid.NewGuid(), "b")
                .AsTask()
        );

        var middle = await FailureOf(() =>
            session.AddFamily(Guid.NewGuid(), "new", child, "a", Guid.NewGuid(), "b").AsTask()
        );

        // A toy of the name is there: the third statement fails.
        var last = await FailureOf(() =>
            session
                .AddFamilyOfNames(Guid.NewGuid(), "freed", Guid.NewGuid(), Guid.NewGuid())
                .AsTask()
        );

        var expected =
            provider == "postgres"
                ? (
                    "23505 parent parent_name_key",
                    "23505 child child_pkey",
                    "23505 toy toy_label_key"
                )
                : ("batches.parent.name", "batches.child.id", "batches.toy.label");

        await Assert.That(first).Contains(expected.Item1);
        await Assert.That(middle).Contains(expected.Item2);
        await Assert.That(last).Contains(expected.Item3);
        await Assert.That(await StateAsync(session)).IsEqualTo(before);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_failure_inside_a_transaction_forbids_its_commit(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var child = Guid.NewGuid();
        await session.AddFamilyOfNames(Guid.NewGuid(), "taken", child, Guid.NewGuid());

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.AddParent(Guid.NewGuid(), "before");

            await Assert
                .That(async () =>
                    await session.AddFamily(Guid.NewGuid(), "new", child, "a", Guid.NewGuid(), "b")
                )
                .Throws<DbException>();

            await Assert
                .That(async () => await transaction.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        await Assert.That(await StateAsync(session)).IsEqualTo("taken:1");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_transaction_decides_whether_a_batch_is_kept(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var abandoned = await session.BeginTransactionAsync())
        {
            await session.AddFamily(
                Guid.NewGuid(),
                "gone",
                Guid.NewGuid(),
                "a",
                Guid.NewGuid(),
                "b"
            );
        }

        await using (var kept = await session.BeginTransactionAsync())
        {
            await session.AddFamily(
                Guid.NewGuid(),
                "kept",
                Guid.NewGuid(),
                "a",
                Guid.NewGuid(),
                "b"
            );
            await kept.CommitAsync();
        }

        await Assert.That(await StateAsync(session)).IsEqualTo("kept:2");
    }

    [Test]
    [Arguments("postgres", false)]
    [Arguments("postgres", true)]
    [Arguments("sqlite", false)]
    [Arguments("sqlite", true)]
    public async Task A_binding_that_matches_no_row_fails_and_keeps_nothing(
        string provider,
        bool inTransaction
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var parent = Guid.NewGuid();
        await session.AddParent(parent, "empty");

        var transaction = inTransaction ? await session.BeginTransactionAsync() : null;

        // No such parent: the child after it would fail too, for another reason, had it been sent.
        await Assert
            .That(async () => await session.TakeStock(Guid.NewGuid(), Guid.NewGuid(), "x"))
            .Throws<InvalidOperationException>()
            .WithMessage("The command returned no row.");

        // No stock: the child before it has been written.
        await Assert
            .That(async () =>
                await session.TakeStockBetween(
                    Guid.NewGuid(),
                    parent,
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    "x"
                )
            )
            .Throws<InvalidOperationException>()
            .WithMessage("The command returned no row.");

        if (transaction is not null)
        {
            await Assert
                .That(async () => await transaction.CommitAsync())
                .Throws<InvalidOperationException>();

            await transaction.DisposeAsync();
        }

        await Assert.That(await StateAsync(session)).IsEqualTo("empty:0");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_version_is_checked_as_before(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var parent = Guid.NewGuid();
        await session.AddParent(parent, "versioned");

        // A binding of another version matches nothing.
        await Assert
            .That(async () => await session.RestockAtVersion(parent, Guid.NewGuid(), 7))
            .Throws<InvalidOperationException>();

        // A command of another version changes nothing, and says so; the binding before it is kept.
        var changed = await session.AddChildAndRestock(parent, Guid.NewGuid(), 7);
        var current = await session.AddChildAndRestock(parent, Guid.NewGuid(), 0);
        await session.RestockAtVersion(parent, Guid.NewGuid(), 1);

        await Assert.That(changed).IsEqualTo(0);
        await Assert.That(current).IsEqualTo(1);
        await Assert.That(await StateAsync(session)).IsEqualTo("versioned:3");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_key_that_the_database_numbers_is_waited_for(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddCounted("a", Guid.NewGuid(), "a");
        await session.AddCounted("b", Guid.NewGuid(), "b");
        var notes = await session.Notes().ToListAsync();

        await Assert.That(string.Join(",", notes.Select(x => x.Number))).IsEqualTo("1,2");
    }

    [Test]
    public async Task Each_run_of_a_split_mutation_takes_one_round_trip()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var relay = StallingRelay.To(harness.ConnectionString);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            relay.Through(harness.ConnectionString)
        );

        await using var session = await factory.OpenSessionAsync();
        var parent = Guid.NewGuid();
        await session.AddParent(parent, "stocked");
        await session.AddChildAndRestock(parent, Guid.NewGuid(), 0);

        // The generated key: its insert with the begin, the note, the commit.
        relay.CountTrips();
        await session.AddCounted("a", Guid.NewGuid(), "a");
        var counted = relay.Trips;

        // The update that may match nothing: it with the begin, the child, the commit.
        relay.CountTrips();
        await session.TakeStock(parent, Guid.NewGuid(), "x");
        var updated = relay.Trips;

        // Inside a transaction a batch is one trip too.
        await using var transaction = await session.BeginTransactionAsync();
        await session.AddParent(Guid.NewGuid(), "opens");
        relay.CountTrips();
        await session.AddTwoChildren(parent, Guid.NewGuid(), Guid.NewGuid());
        var inside = relay.Trips;

        await Assert.That((counted, updated, inside)).IsEqualTo((3, 3, 1));
    }

    [Test]
    public async Task Shared_parts_are_compared_before_anything_is_sent()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var relay = StallingRelay.To(harness.ConnectionString);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            relay.Through(harness.ConnectionString)
        );

        await using var session = await factory.OpenSessionAsync();
        await session.Parents().ToListAsync();
        relay.CountTrips();

        await Assert
            .That(async () =>
                await Tenancy.TenancyCommands.EnrollBesideANewStudent(
                    session,
                    1,
                    1,
                    2,
                    "new",
                    new Tenancy.StudentKey(2, 3)
                )
            )
            .Throws<SharedPartMismatchException>();

        await Assert.That(relay.Trips).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Cancelling_a_batch_that_waits_keeps_nothing(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var other = await harness.Factory.OpenSessionAsync();
        var parent = Guid.NewGuid();
        var second = Guid.NewGuid();
        await session.AddParent(parent, "held");

        // The second child waits for the other transaction: on SQLite, the whole batch for its write lock.
        await using var blocker = await other.BeginTransactionAsync();
        await other.TakeStock(parent, second, "blocker");

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(700));

        await Assert
            .That(async () =>
                await session.AddTwoChildren(parent, Guid.NewGuid(), second, cancellation.Token)
            )
            .Throws<OperationCanceledException>();

        await blocker.RollbackAsync();

        await Assert.That(await session.ChildrenOf(parent).ToListAsync()).IsEmpty();
    }

    [Test]
    public async Task A_second_call_is_refused_while_a_batch_runs_on_PostgreSQL()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var other = await harness.Factory.OpenSessionAsync();
        var parent = Guid.NewGuid();
        var second = Guid.NewGuid();
        await session.AddParent(parent, "held");
        await using var blocker = await other.BeginTransactionAsync();
        await other.TakeStock(parent, second, "blocker");

        var waiting = session.AddTwoChildren(parent, Guid.NewGuid(), second).AsTask();
        await Task.Delay(500);

        await Assert
            .That(async () => await session.AddTwoChildren(parent, Guid.NewGuid(), Guid.NewGuid()))
            .Throws<NpgsqlOperationInProgressException>();

        await blocker.RollbackAsync();

        // The refused call was made inside the transaction of the block, so the block keeps nothing (070).
        await Assert.That(async () => await waiting).Throws<InvalidOperationException>();
        await Assert.That(await session.ChildrenOf(parent).ToListAsync()).IsEmpty();
    }

    // The commit of the batch is the server's own, so its refusal comes after every statement was answered.
    [Test]
    public async Task A_constraint_that_waits_for_the_commit_still_fails_the_call()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync();

        await using (
            var defer = new NpgsqlCommand(
                """
                DO $$ DECLARE name text; BEGIN
                  SELECT conname INTO name FROM pg_constraint
                   WHERE conrelid = 'batches.child'::regclass AND contype = 'f';
                  EXECUTE format('ALTER TABLE batches.child ALTER CONSTRAINT %I DEFERRABLE INITIALLY DEFERRED', name);
                END $$
                """,
                connection
            )
        )
        {
            await defer.ExecuteNonQueryAsync();
        }

        await using var session = await harness.Factory.OpenSessionAsync();

        var failure = await FailureOf(() =>
            session.AddTwoChildren(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()).AsTask()
        );

        await using var count = new NpgsqlCommand("SELECT count(*) FROM batches.child", connection);

        await Assert.That(failure).Contains("23503");
        await Assert.That(await count.ExecuteScalarAsync()).IsEqualTo(0L);
    }

    // A statement that has rows of its own where a count was asked for does not hide what the commit refuses.
    [Test]
    public async Task A_refusal_after_rows_that_were_not_asked_for_still_fails_the_call()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync();

        await using (
            var defer = new NpgsqlCommand(
                """
                CREATE TABLE batches.pending (id int REFERENCES batches.counter DEFERRABLE INITIALLY DEFERRED)
                """,
                connection
            )
        )
        {
            await defer.ExecuteNonQueryAsync();
        }

        await using var session = await harness.Factory.OpenSessionAsync();
        var batch = new StatementBatch();
        batch.AddCount(new PreparedStatement("SELECT 1"));
        batch.AddCount(new PreparedStatement("INSERT INTO batches.pending VALUES (1)"));

        var failure = await FailureOf(() => session.ExecuteBatchAsync(batch).AsTask());

        await Assert.That(failure).Contains("23503");
    }

    // Too late to cancel is too late to report it: the rows are kept, and the caller has to hear that.
    [Test]
    public async Task Cancelling_after_the_answers_does_not_say_that_nothing_was_kept()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        using var cancellation = new CancellationTokenSource();
        var batch = new StatementBatch();

        batch.AddRow(
            new PreparedStatement(
                """INSERT INTO "batches"."note" ("id", "number", "text") VALUES (gen_random_uuid(), 1, 'a') RETURNING "number" """
            ),
            reader =>
            {
                cancellation.Cancel();

                return reader.GetValue<int>(0);
            }
        );

        batch.AddCount(
            new PreparedStatement(
                """INSERT INTO "batches"."note" ("id", "number", "text") VALUES (gen_random_uuid(), 2, 'b')"""
            )
        );

        var outcome = await FailureOf(() =>
            session.ExecuteBatchAsync(batch, cancellation.Token).AsTask()
        );

        var kept = (await session.Notes().ToListAsync()).Count;

        await Assert.That((outcome, kept)).IsEqualTo(("none", 2));
    }

    [Test]
    public async Task A_batch_on_the_connection_of_the_application_keeps_its_earlier_work()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync();

        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await using var session = GoodbPostgres.CreateSession(connection, transaction);
            var parent = Guid.NewGuid();
            var child = Guid.NewGuid();
            await session.AddFamilyOfNames(parent, "theirs", child, Guid.NewGuid());

            await Assert
                .That(async () => await session.AddTwoChildren(parent, Guid.NewGuid(), child))
                .Throws<DbException>();

            await transaction.CommitAsync();
        }

        await using var reading = await harness.Factory.OpenSessionAsync();

        await Assert.That(await StateAsync(reading)).IsEqualTo("theirs:1");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Each_statement_of_a_batch_is_logged(string provider)
    {
        var log = new RecordedLog();
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await using var factory =
            provider == "postgres"
                ? GoodbPostgres.CreateSessionFactory(harness.ConnectionString, log.ForPostgreSql())
                : GoodbSqlite.CreateSessionFactory(harness.ConnectionString, log.ForSqlite());

        await using var session = await factory.OpenSessionAsync();
        var child = Guid.NewGuid();
        await session.AddFamilyOfNames(Guid.NewGuid(), "secret", child, Guid.NewGuid());
        var succeeded = Statements(log);
        var values = string.Join(" ", log.Entries.Select(x => x.Message));
        log.Clear();

        await FailureOf(() =>
            session.AddFamily(Guid.NewGuid(), "new", child, "a", Guid.NewGuid(), "b").AsTask()
        );

        // As the mutations of one statement, which take the first row and stop.
        await Assert
            .That(succeeded)
            .IsEqualTo(
                $"{SqlLogEvents.StatementStopped}:1,{SqlLogEvents.StatementStopped}:1,"
                    + $"{SqlLogEvents.StatementStopped}:1"
            );

        await Assert.That(values).DoesNotContain("secret");

        await Assert
            .That(Statements(log))
            .IsEqualTo($"{SqlLogEvents.StatementStopped}:1,{SqlLogEvents.StatementFailed}:0");
    }

    // What the server ran before the statement that fails in C# is logged as run.
    [Test]
    public async Task A_row_that_cannot_be_read_is_logged_as_the_failure_of_its_statement()
    {
        var log = new RecordedLog();
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        await using var factory = GoodbPostgres.CreateSessionFactory(
            harness.ConnectionString,
            log.ForPostgreSql()
        );

        await using var session = await factory.OpenSessionAsync();
        var batch = NotesOfWhichTheLastIsUnread();

        await Assert
            .That(async () => await session.ExecuteBatchAsync(batch))
            .Throws<FormatException>();

        await Assert
            .That(Statements(log))
            .IsEqualTo($"{SqlLogEvents.StatementExecuted}:1,{SqlLogEvents.StatementFailed}:0");
    }

    // Decided with the one round trip: what the database does not take for a failure is committed with the batch.
    // A block is never half saved, with a transaction of the caller or without one (070).
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_block_whose_insert_a_trigger_suppresses_keeps_nothing(bool inTransaction)
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        var parent = Guid.NewGuid();
        await session.AddParent(parent, "ada");

        await harness.ExecuteAsync(
            """
            CREATE FUNCTION batches.skip_two() RETURNS trigger LANGUAGE plpgsql AS
                'BEGIN IF NEW.label = ''two'' THEN RETURN NULL; END IF; RETURN NEW; END';
            CREATE TRIGGER skip_two BEFORE INSERT ON batches.child
                FOR EACH ROW EXECUTE FUNCTION batches.skip_two();
            """
        );

        await using (var transaction = inTransaction ? await session.BeginTransactionAsync() : null)
        {
            await Assert
                .That(async () =>
                    await session.AddTwoChildren(parent, Guid.NewGuid(), Guid.NewGuid())
                )
                .Throws<InvalidOperationException>()
                .WithMessageContaining("returned no row");
        }

        var children = await session.ChildrenOf(parent).ToListAsync();

        await Assert.That(children).IsEmpty();
    }

    [Test]
    [Arguments(false, 2)]
    [Arguments(true, 0)]
    public async Task A_row_that_C_sharp_cannot_read_keeps_the_batch_unless_in_a_transaction(
        bool inTransaction,
        int kept
    )
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = inTransaction ? await session.BeginTransactionAsync() : null)
        {
            await Assert
                .That(async () => await session.ExecuteBatchAsync(NotesOfWhichTheLastIsUnread()))
                .Throws<FormatException>();
        }

        await Assert.That((await session.Notes().ToListAsync()).Count).IsEqualTo(kept);
    }

    // The row is the first failure; the reader would throw that of the later statement over it when it is disposed.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_row_that_C_sharp_cannot_read_is_the_failure_although_a_later_statement_fails_too(
        bool inTransaction
    )
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        var batch = new StatementBatch();

        batch.AddRow<int>(
            new PreparedStatement(
                """INSERT INTO "batches"."note" ("id", "number", "text") VALUES (gen_random_uuid(), 1, 'a') RETURNING "number" """
            ),
            _ => throw new FormatException("unreadable")
        );

        batch.AddCount(new PreparedStatement("""UPDATE "batches"."note" SET "number" = 1 / 0"""));

        await using (var transaction = inTransaction ? await session.BeginTransactionAsync() : null)
        {
            await Assert
                .That(async () => await session.ExecuteBatchAsync(batch))
                .Throws<FormatException>();
        }

        await Assert.That((await session.Notes().ToListAsync()).Count).IsEqualTo(0);
    }

    // A count may have a result set, with rows or without, which is not that of the row after it.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Each_row_is_that_of_its_own_statement(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var batch = new StatementBatch();

        batch.AddCount(new PreparedStatement("SELECT 1"));
        batch.AddCount(new PreparedStatement("SELECT 1 WHERE 1 = 0"));
        var two = batch.AddRow(new PreparedStatement("SELECT 2"), x => x.GetValue<int>(0));

        var none = batch.AddRow(
            new PreparedStatement("SELECT 3 WHERE 1 = 0"),
            x => x.GetValue<int>(0),
            mayGiveNoRow: true
        );

        batch.AddCount(new PreparedStatement("SELECT 4 UNION ALL SELECT 5"));
        var six = batch.AddRow(new PreparedStatement("SELECT 6"), x => x.GetValue<int>(0));
        batch.AddCount(new PreparedStatement("SELECT 7"));

        await session.ExecuteBatchAsync(batch);

        await Assert.That((two.Value, none.Value, six.Value)).IsEqualTo((2, 0, 6));
        await Assert.That((two.RowsAffected, none.RowsAffected)).IsEqualTo((1, 0));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_statement_that_has_no_result_lacks_its_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var batch = new StatementBatch();
        var table = provider == "postgres" ? "batches.note" : "\"batches.note\"";

        batch.AddRow(new PreparedStatement($"DELETE FROM {table}"), x => x.GetValue<int>(0));
        batch.AddRow(new PreparedStatement("SELECT 2"), x => x.GetValue<int>(0));

        await Assert
            .That(async () => await session.ExecuteBatchAsync(batch))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("returned no row");
    }

    // Its answers are those of the first run, and would be taken for those of the second.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_batch_runs_once(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var batch = new StatementBatch();

        batch.AddRow(new PreparedStatement("SELECT 1"), reader => reader.GetValue<int>(0));
        await session.ExecuteBatchAsync(batch);

        await Assert
            .That(async () => await session.ExecuteBatchAsync(batch))
            .Throws<InvalidOperationException>();
    }

    // The database may have written it: a row that C# fails to read answers nothing, and the batch was sent all the same.
    [Test]
    [Arguments("postgres", false, 2)]
    [Arguments("sqlite", false, 0)]
    [Arguments("postgres", true, 0)]
    [Arguments("sqlite", true, 0)]
    public async Task A_batch_whose_first_row_was_not_read_is_not_sent_again(
        string provider,
        bool inTransaction,
        int kept
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var batch = NotesOfWhichTheFirstIsUnread(provider);

        await using (var transaction = inTransaction ? await session.BeginTransactionAsync() : null)
        {
            await Assert
                .That(async () => await session.ExecuteBatchAsync(batch))
                .Throws<FormatException>();
        }

        await Assert
            .That(async () => await session.ExecuteBatchAsync(batch))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("already been sent");

        await Assert.That((await session.Notes().ToListAsync()).Count).IsEqualTo(kept);
    }

    // The first waits for its transaction, and has not sent the batch yet.
    [Test]
    public async Task A_batch_that_another_call_is_sending_is_not_sent_by_this_one()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        var begin = new TaskCompletionSource();

        var received = new ReceivedStatements(
            GoodbSqlite.CreateDataSource(harness.ConnectionString)
        )
        {
            FirstBeginWaitsFor = begin.Task,
        };

        await using var sessions = new SessionFactory(received);
        await using var first = await sessions.OpenSessionAsync();
        await using var second = await sessions.OpenSessionAsync();
        var batch = new StatementBatch();
        batch.AddCount(new PreparedStatement("SELECT 1"));

        var sending = first.ExecuteBatchAsync(batch).AsTask();

        await Assert
            .That(async () => await second.ExecuteBatchAsync(batch))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("already been sent");

        begin.SetResult();
        await sending;
    }

    private static StatementBatch NotesOfWhichTheFirstIsUnread(string provider)
    {
        var batch = new StatementBatch();
        var table = provider == "postgres" ? "batches.note" : "\"batches.note\"";

        batch.AddRow<int>(
            new PreparedStatement(
                $"INSERT INTO {table} (id, number, text) VALUES ('{Guid.NewGuid()}', 1, 'a') RETURNING number"
            ),
            _ => throw new FormatException("unreadable")
        );

        batch.AddCount(
            new PreparedStatement(
                $"INSERT INTO {table} (id, number, text) VALUES ('{Guid.NewGuid()}', 2, 'b')"
            )
        );

        return batch;
    }

    private static StatementBatch NotesOfWhichTheLastIsUnread()
    {
        var batch = new StatementBatch();

        batch.AddCount(
            new PreparedStatement(
                """INSERT INTO "batches"."note" ("id", "number", "text") VALUES (gen_random_uuid(), 1, 'a')"""
            )
        );

        batch.AddRow<int>(
            new PreparedStatement(
                """INSERT INTO "batches"."note" ("id", "number", "text") VALUES (gen_random_uuid(), 2, 'b') RETURNING "number" """
            ),
            _ => throw new FormatException("unreadable")
        );

        return batch;
    }

    private static string Statements(RecordedLog log) =>
        string.Join(
            ",",
            log.Entries.Where(x => x.Properties.ContainsKey("Sql"))
                .Select(x => $"{x.Event.Id}:{x.Rows}")
        );

    private static async Task SeedToyAsync(
        ProviderHarness harness,
        string provider,
        string label,
        Guid owner
    )
    {
        await using DbConnection connection =
            provider == "postgres"
                ? new NpgsqlConnection(harness.ConnectionString)
                : new SqliteConnection(harness.ConnectionString);

        await connection.OpenAsync();

        await using var session = connection is NpgsqlConnection postgres
            ? GoodbPostgres.CreateSession(postgres)
            : GoodbSqlite.CreateSession((SqliteConnection)connection);

        await session.AddToy(Guid.NewGuid(), label, owner);
    }

    // Each parent and how many children it has.
    private static async Task<string> StateAsync(ISession session)
    {
        var states = new List<string>();

        foreach (var parent in await session.Parents().ToListAsync())
        {
            var children = await session.ChildrenOf(parent.Id).ToListAsync();
            states.Add($"{parent.Name}:{children.Count}");
        }

        return string.Join(",", states);
    }

    // What the caller can tell failures apart by.
    private static async Task<string> FailureOf(Func<Task> call)
    {
        try
        {
            await call();

            return "none";
        }
        catch (PostgresException x)
        {
            return $"{x.SqlState} {x.TableName} {x.ConstraintName}";
        }
        catch (Exception x)
        {
            return $"{x.GetType().Name} {x.Message}";
        }
    }
}
