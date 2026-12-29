using System.Data;
using System.Data.Common;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence.Logging;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Catalog;
using Microsoft.Data.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A session over a connection and a transaction of the application (051), on PostgreSQL and SQLite.</summary>
public sealed class ExistingConnectionConformanceTests
{
    private const string NothingRefused = "nothing was refused";

    public enum UnitLeft
    {
        Disposed,
        RolledBack,
        Committed,
        WithTheSession,
    }

    [Test]
    [Arguments("postgres", true)]
    [Arguments("postgres", false)]
    [Arguments("sqlite", true)]
    [Arguments("sqlite", false)]
    public async Task The_caller_keeps_or_drops_both_sides_together(string provider, bool commits)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var id = Guid.NewGuid();
        await caller.BeginAsync();
        await caller.NoteAsync("before");

        await using (var session = caller.Session())
        {
            await session.CreateWidget(id, "goodb", 1);
            await caller.NoteAsync("between");
            await Assert.That(await session.GetAsync(new WidgetKey(id))).IsNotNull();
        }

        await caller.NoteAsync("disposed");

        if (commits)
        {
            await caller.CommitAsync();
        }
        else
        {
            await caller.RollbackAsync();
        }

        await Assert.That(caller.Connection.State).IsEqualTo(ConnectionState.Open);
        await Assert.That(await WidgetExists(harness, id)).IsEqualTo(commits);
        await Assert.That((await Caller.NotesAsync(harness)).Count).IsEqualTo(commits ? 3 : 0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_transaction_given_cannot_be_begun_again(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var id = Guid.NewGuid();
        await caller.BeginAsync();
        await using var session = caller.Session();

        var refusal = await RefusalOf(async () => await session.BeginTransactionAsync());

        await Assert.That(refusal).Contains("already has the transaction");
        await session.CreateWidget(id, "after", 1);
        await caller.CommitAsync();
        await Assert.That(await WidgetExists(harness, id)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_with_block_that_fails_leaves_nothing_and_the_transaction_goes_on(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var (kept, lost, article) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await caller.BeginAsync();
        await using var session = caller.Session();
        await session.CreateAuthorWithArticle(kept, "Ada", article, "Notes");
        await caller.NoteAsync("before");

        // The author insert succeeds; the article insert then violates its primary key.
        await Assert
            .That(async () => await session.CreateAuthorWithArticle(lost, "Bob", article, "Copy"))
            .Throws<DbException>();

        await caller.NoteAsync("after");
        await caller.CommitAsync();

        await Assert.That(await AuthorExists(harness, kept)).IsTrue();
        await Assert.That(await AuthorExists(harness, lost)).IsFalse();
        await Assert.That((await Caller.NotesAsync(harness)).Count).IsEqualTo(2);
    }

    [Test]
    [Arguments("postgres", true)]
    [Arguments("postgres", false)]
    [Arguments("sqlite", true)]
    [Arguments("sqlite", false)]
    public async Task A_joined_unit_is_a_savepoint_of_the_transaction(string provider, bool commits)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var (before, inside) = (Guid.NewGuid(), Guid.NewGuid());
        await caller.BeginAsync();
        await using var session = caller.Session();
        await session.CreateWidget(before, "before", 1);

        await using (var unit = await session.JoinOrBeginTransactionAsync())
        {
            await session.CreateWidget(inside, "inside", 1);

            if (commits)
            {
                await unit.CommitAsync();
            }
        }

        await caller.CommitAsync();

        await Assert.That(await WidgetExists(harness, before)).IsTrue();
        await Assert.That(await WidgetExists(harness, inside)).IsEqualTo(commits);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_part_of_a_unit_left_without_commit_forbids_its_commit(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var id = Guid.NewGuid();
        await caller.BeginAsync();
        await using var session = caller.Session();

        await using (var unit = await session.JoinOrBeginTransactionAsync())
        {
            await using (await session.JoinOrBeginTransactionAsync())
            {
                await session.CreateWidget(id, "part", 1);
            }

            await Assert
                .That(async () => await unit.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        await caller.CommitAsync();
        await Assert.That(await WidgetExists(harness, id)).IsFalse();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Disposing_the_session_rolls_back_a_unit_left_open(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var id = Guid.NewGuid();
        await caller.BeginAsync();
        var session = caller.Session();
        var unit = await session.JoinOrBeginTransactionAsync();
        await session.CreateWidget(id, "open", 1);

        await session.DisposeAsync();
        await unit.DisposeAsync();
        await caller.NoteAsync("after");
        await caller.CommitAsync();

        await Assert.That(await WidgetExists(harness, id)).IsFalse();
        await Assert.That((await Caller.NotesAsync(harness)).Count).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_failure_of_the_caller_leaves_the_end_to_the_caller(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var id = Guid.NewGuid();
        await caller.BeginAsync();
        await using var session = caller.Session();
        await session.CreateWidget(id, "goodb", 1);

        await Assert
            .That(async () => await caller.ExecuteAsync("INSERT INTO caller_note VALUES (NULL)"))
            .Throws<DbException>();

        if (provider == "postgres")
        {
            await Assert
                .That(async () => await session.GetAsync(new WidgetKey(id)))
                .Throws<PostgresException>();
        }
        else
        {
            await Assert.That(await session.GetAsync(new WidgetKey(id))).IsNotNull();
        }

        await caller.RollbackAsync();
        await Assert.That(await WidgetExists(harness, id)).IsFalse();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_failure_of_Goodb_does_to_the_transaction_what_the_driver_does(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var id = Guid.NewGuid();
        await caller.BeginAsync();
        await caller.NoteAsync("before");
        await using var session = caller.Session();
        await session.CreateWidget(id, "first", 1);

        await Assert
            .That(async () => await session.CreateWidget(id, "duplicate", 1))
            .Throws<DbException>();

        if (provider == "postgres")
        {
            await Assert
                .That(async () => await caller.NoteAsync("refused"))
                .Throws<PostgresException>();

            await caller.RollbackAsync();
            await Assert.That(await Caller.NotesAsync(harness)).IsEmpty();
        }
        else
        {
            await caller.NoteAsync("after");
            await caller.CommitAsync();
            await Assert.That((await Caller.NotesAsync(harness)).Count).IsEqualTo(2);
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Two_sessions_one_after_the_other_share_the_transaction(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        await caller.BeginAsync();

        await using (var session = caller.Session())
        {
            await session.CreateAuthorWithArticle(first, "Ada", Guid.NewGuid(), "One");
        }

        await using (var session = caller.Session())
        {
            await Assert.That(await session.GetAsync(new AuthorKey(first))).IsNotNull();
            await session.CreateAuthorWithArticle(second, "Bob", Guid.NewGuid(), "Two");
        }

        await caller.CommitAsync();

        await Assert.That(await AuthorExists(harness, first)).IsTrue();
        await Assert.That(await AuthorExists(harness, second)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Without_a_transaction_the_session_owns_the_ones_it_begins(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var (alone, kept, dropped) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var session = caller.Session();
        await session.CreateWidget(alone, "alone", 1);
        await Assert.That(await WidgetExists(harness, alone)).IsTrue();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.CreateWidget(kept, "kept", 1);
            await caller.NoteAsync("inside");
            await transaction.CommitAsync();
        }

        await session.BeginTransactionAsync();
        await session.CreateWidget(dropped, "dropped", 1);
        await session.DisposeAsync();
        await caller.NoteAsync("disposed");

        await Assert.That(caller.Connection.State).IsEqualTo(ConnectionState.Open);
        await Assert.That(await WidgetExists(harness, kept)).IsTrue();
        await Assert.That(await WidgetExists(harness, dropped)).IsFalse();
        await Assert.That((await Caller.NotesAsync(harness)).Count).IsEqualTo(2);
    }

    [Test]
    [Arguments("postgres", false)]
    [Arguments("postgres", true)]
    [Arguments("sqlite", false)]
    [Arguments("sqlite", true)]
    public async Task A_session_disposed_after_the_transaction_or_the_connection_does_not_fail(
        string provider,
        bool closed
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var id = Guid.NewGuid();
        await caller.BeginAsync();
        var session = caller.Session();
        var unit = await session.JoinOrBeginTransactionAsync();
        await session.CreateWidget(id, "unit", 1);

        if (closed)
        {
            await caller.Connection.CloseAsync();
        }
        else
        {
            await caller.CommitAsync();
        }

        await unit.DisposeAsync();
        await session.DisposeAsync();

        // The caller committed with the unit open: its statements were part of the transaction.
        await Assert.That(await WidgetExists(harness, id)).IsEqualTo(!closed);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_session_disposed_while_its_rows_are_read_frees_the_connection(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        await caller.BeginAsync();
        var session = caller.Session();
        await session.CreateWidget(Guid.NewGuid(), "same", 1);
        await session.CreateWidget(Guid.NewGuid(), "same", 2);
        var rows = session.WidgetsByName("same").GetAsyncEnumerator();
        await rows.MoveNextAsync();

        await session.DisposeAsync();

        await Assert.That(async () => await rows.MoveNextAsync()).Throws<ObjectDisposedException>();
        await rows.DisposeAsync();
        await caller.NoteAsync("free");
        await caller.CommitAsync();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_connection_closed_before_the_session_and_its_transaction_does_not_fail_them(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var id = Guid.NewGuid();
        var session = caller.Session();
        var transaction = await session.BeginTransactionAsync();
        await session.CreateWidget(id, "lost", 1);

        await caller.Connection.CloseAsync();
        await transaction.DisposeAsync();
        await session.DisposeAsync();

        await Assert.That(await WidgetExists(harness, id)).IsFalse();
    }

    // As on a session of a factory: the reader that runs is the session's own.
    [Test]
    public async Task Sqlite_takes_a_write_inside_the_enumeration_of_the_same_session()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var caller = await Caller.ConnectAsync(harness, "sqlite");
        await caller.BeginAsync();
        await using var session = caller.Session();
        var id = Guid.NewGuid();
        await session.CreateWidget(Guid.NewGuid(), "same", 1);
        await session.CreateWidget(Guid.NewGuid(), "same", 2);

        await foreach (var _ in session.WidgetsByName("same"))
        {
            await session.CreateWidget(id, "during", 1);
            break;
        }

        await caller.CommitAsync();
        await Assert.That(await WidgetExists(harness, id)).IsTrue();
    }

    [Test]
    public async Task Postgres_rolls_back_the_unit_of_a_session_disposed_while_its_call_runs()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var caller = await Caller.ConnectAsync(harness, "postgres");
        await using var holder = await Caller.OpenAsync(harness, "postgres");
        var id = Guid.NewGuid();
        await caller.BeginAsync();
        var session = caller.Session();
        await session.JoinOrBeginTransactionAsync();
        await holder.BeginAsync();
        await holder.ExecuteAsync("LOCK TABLE catalog.widget IN EXCLUSIVE MODE");
        var waiting = session.CreateWidget(id, "abandoned", 1).AsTask();
        await UntilAStatementWaitsAsync(harness);

        await session.DisposeAsync();
        await holder.CommitAsync();
        await waiting;

        await Assert.That(caller.Connection.State).IsEqualTo(ConnectionState.Open);
        await caller.NoteAsync("after");
        await caller.CommitAsync();
        await Assert.That(await WidgetExists(harness, id)).IsFalse();
    }

    // The enumerator is left as it is: disposing the session alone has to end its statement.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Disposing_the_session_ends_the_statement_of_a_paused_enumeration(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        await caller.BeginAsync();
        var session = caller.Session();
        await session.CreateWidget(Guid.NewGuid(), "same", 1);
        await session.CreateWidget(Guid.NewGuid(), "same", 2);
        var rows = session.WidgetsByName("same").GetAsyncEnumerator();
        await rows.MoveNextAsync();

        await session.DisposeAsync();

        await using (var next = caller.Session())
        {
            await next.CreateWidget(Guid.NewGuid(), "next", 1);
        }

        await rows.DisposeAsync();
        await caller.CommitAsync();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_unit_committed_inside_its_own_enumeration_is_kept_whole_or_not_at_all(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var id = Guid.NewGuid();
        await caller.BeginAsync();
        await using var session = caller.Session();
        await session.CreateWidget(Guid.NewGuid(), "same", 1);
        await session.CreateWidget(Guid.NewGuid(), "same", 2);
        var committed = false;

        await using (var unit = await session.JoinOrBeginTransactionAsync())
        {
            await session.CreateWidget(id, "unit", 1);

            await using var rows = session.WidgetsByName("same").GetAsyncEnumerator();
            await rows.MoveNextAsync();

            // PostgreSQL refuses it, as it does a commit of its own transaction; SQLite takes it.
            try
            {
                await unit.CommitAsync();
                committed = true;
            }
            catch (InvalidOperationException) { }
        }

        await caller.CommitAsync();

        await Assert.That(committed).IsEqualTo(provider == "sqlite");
        await Assert.That(await WidgetExists(harness, id)).IsEqualTo(committed);
    }

    // PostgreSQL takes no rollback while the reader of the caller runs: the unit cannot be undone alone, and a commit
    // of the caller would keep its work.
    [Test]
    [Arguments(UnitLeft.Disposed)]
    [Arguments(UnitLeft.RolledBack)]
    [Arguments(UnitLeft.Committed)]
    [Arguments(UnitLeft.WithTheSession)]
    public async Task Postgres_saves_nothing_of_a_unit_left_while_the_caller_was_reading(
        UnitLeft left
    )
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var caller = await Caller.ConnectAsync(harness, "postgres");
        var lost = Guid.NewGuid();
        await caller.BeginAsync();
        await caller.NoteAsync("before");
        var session = caller.Session();
        var unit = await session.JoinOrBeginTransactionAsync();
        await session.CreateWidget(lost, "lost", 1);

        await using (var command = caller.Command("SELECT generate_series(1, 2)"))
        await using (var reader = await command.ExecuteReaderAsync())
        {
            await LeaveAsync(left, session, unit);
        }

        await Assert
            .That(async () => await caller.NoteAsync("after"))
            .Throws<InvalidOperationException>();

        await Assert
            .That(async () => await caller.CommitAsync())
            .Throws<InvalidOperationException>();

        await session.DisposeAsync();
        await Assert.That(await WidgetExists(harness, lost)).IsFalse();
        await Assert.That(await Caller.NotesAsync(harness)).IsEmpty();

        // The server has ended the transaction, and holds no lock of it.
        await harness.ExecuteAsync(
            "BEGIN; LOCK TABLE catalog.widget IN ACCESS EXCLUSIVE MODE NOWAIT; COMMIT"
        );
    }

    [Test]
    public async Task Postgres_says_why_it_closed_the_connection_to_who_uses_the_session_again()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var caller = await Caller.ConnectAsync(harness, "postgres");
        await caller.BeginAsync();
        await using var session = caller.Session();
        var unit = await session.JoinOrBeginTransactionAsync();

        await using (var command = caller.Command("SELECT generate_series(1, 2)"))
        await using (var reader = await command.ExecuteReaderAsync())
        {
            await unit.DisposeAsync();
        }

        var refusal = await RefusalOf(async () =>
            await session.GetAsync(new WidgetKey(Guid.NewGuid()))
        );

        await Assert.That(refusal).Contains("Goodb closed the connection");
        await Assert.That(refusal).Contains("nothing of the transaction was saved");
    }

    // Releasing a savepoint of its own that is older removes that of the unit and keeps the work, which nothing can then
    // undo alone. Rolling back to it undoes the work, and the session cannot tell the two apart.
    [Test]
    [Arguments("postgres", "RELEASE SAVEPOINT mine", true)]
    [Arguments("postgres", "RELEASE SAVEPOINT mine", false)]
    [Arguments("postgres", "ROLLBACK TO SAVEPOINT mine", false)]
    [Arguments("sqlite", "RELEASE SAVEPOINT mine", true)]
    [Arguments("sqlite", "RELEASE SAVEPOINT mine", false)]
    [Arguments("sqlite", "ROLLBACK TO SAVEPOINT mine", false)]
    public async Task A_unit_whose_savepoint_the_caller_removed_is_never_saved_in_silence(
        string provider,
        string removal,
        bool commitsTheUnit
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var id = Guid.NewGuid();
        await caller.BeginAsync();
        await caller.ExecuteAsync("SAVEPOINT mine");
        await using var session = caller.Session();
        var unit = await session.JoinOrBeginTransactionAsync();
        await session.CreateWidget(id, "removed", 1);
        await caller.ExecuteAsync(removal);

        // Each asserts that leaving the unit was refused.
        await LeaveAsync(commitsTheUnit ? UnitLeft.Committed : UnitLeft.RolledBack, session, unit);

        // What the application sends next would otherwise commit on its own.
        await Assert.That(async () => await caller.NoteAsync("next")).Throws<Exception>();
        await Assert.That(async () => await caller.CommitAsync()).Throws<Exception>();
        await Assert.That(await WidgetExists(harness, id)).IsFalse();
        await Assert.That(await Caller.NotesAsync(harness)).IsEmpty();
    }

    // The application committed with a unit open, which is its choice; what it begins afterwards is not the session's.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Sqlite_leaves_alone_a_transaction_begun_after_a_commit_over_an_open_unit(
        bool commitsTheUnit
    )
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var caller = await Caller.ConnectAsync(harness, "sqlite");
        await caller.BeginAsync();
        var session = caller.Session();
        var unit = await session.JoinOrBeginTransactionAsync();
        await session.CreateWidget(Guid.NewGuid(), "committed", 1);
        await caller.CommitAsync();
        await caller.BeginAsync();
        await caller.NoteAsync("next");

        if (commitsTheUnit)
        {
            await Assert
                .That(async () => await unit.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        await unit.DisposeAsync();
        await session.DisposeAsync();
        await caller.CommitAsync();

        await Assert.That((await Caller.NotesAsync(harness)).Count).IsEqualTo(1);
    }

    // The driver uses its transaction object again, so the unit cannot be told from one of the next transaction.
    [Test]
    public async Task Postgres_saves_nothing_of_a_transaction_begun_after_a_commit_over_an_open_unit()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var caller = await Caller.ConnectAsync(harness, "postgres");
        var committed = Guid.NewGuid();
        await caller.BeginAsync();
        await using var session = caller.Session();
        var unit = await session.JoinOrBeginTransactionAsync();
        await session.CreateWidget(committed, "committed", 1);
        await caller.CommitAsync();
        await caller.BeginAsync();
        await caller.NoteAsync("next");

        await unit.DisposeAsync();

        await Assert
            .That(async () => await caller.CommitAsync())
            .Throws<InvalidOperationException>();

        await Assert.That(await WidgetExists(harness, committed)).IsTrue();
        await Assert.That(await Caller.NotesAsync(harness)).IsEmpty();
    }

    // Sessions are used one after the other; when two are not, neither is to take the savepoint of the other for its own.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_unit_left_under_that_of_another_session_is_not_saved(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        await caller.BeginAsync();
        await using var one = caller.Session();
        await using var other = caller.Session();
        var unit = await one.JoinOrBeginTransactionAsync();
        await one.CreateWidget(first, "first", 1);
        var nested = await other.JoinOrBeginTransactionAsync();
        await other.CreateWidget(second, "second", 1);

        await unit.DisposeAsync();

        // Leaving the first took the second with it, so that one cannot be committed, nor the transaction kept.
        await Assert.That(async () => await nested.CommitAsync()).Throws<Exception>();

        try
        {
            await caller.CommitAsync();
        }
        catch (InvalidOperationException) { }

        await Assert.That(await WidgetExists(harness, first)).IsFalse();
        await Assert.That(await WidgetExists(harness, second)).IsFalse();
    }

    [Test]
    [Arguments("SELECT body FROM caller_note")]
    [Arguments("INSERT INTO caller_note (body) VALUES ('x'), ('y') RETURNING 1")]
    public async Task Sqlite_undoes_a_unit_left_while_the_caller_was_reading(string statement)
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var caller = await Caller.ConnectAsync(harness, "sqlite");
        var lost = Guid.NewGuid();
        await caller.BeginAsync();
        await caller.NoteAsync("one");
        await caller.NoteAsync("two");
        await using var session = caller.Session();
        var unit = await session.JoinOrBeginTransactionAsync();
        await session.CreateWidget(lost, "lost", 1);

        await using (var command = caller.Command(statement))
        await using (var reader = await command.ExecuteReaderAsync())
        {
            await reader.ReadAsync();
            await unit.DisposeAsync();
        }

        await caller.CommitAsync();

        await Assert.That(await WidgetExists(harness, lost)).IsFalse();
        await Assert.That(await Caller.NotesAsync(harness)).Contains("one");
    }

    [Test]
    public async Task Sqlite_leaves_alone_a_transaction_begun_after_its_own_was_rolled_back()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var caller = await Caller.ConnectAsync(harness, "sqlite");

        await caller.ExecuteAsync(
            """
            CREATE TRIGGER refused BEFORE INSERT ON "catalog.widget" WHEN NEW.name = 'refused'
            BEGIN SELECT RAISE(ROLLBACK, 'refused'); END
            """
        );

        var session = caller.Session();
        var transaction = await session.BeginTransactionAsync();

        await Assert
            .That(async () => await session.CreateWidget(Guid.NewGuid(), "refused", 1))
            .Throws<SqliteException>();

        await caller.BeginAsync();
        await caller.NoteAsync("mine");

        await Assert
            .That(async () => await transaction.CommitAsync())
            .Throws<InvalidOperationException>();

        await transaction.DisposeAsync();
        await session.DisposeAsync();

        await caller.CommitAsync();
        await Assert.That((await Caller.NotesAsync(harness)).Count).IsEqualTo(1);
    }

    // The driver pools the connections of SQLite: the next object is given the one that the last session was on.
    [Test]
    public async Task Sqlite_puts_its_functions_on_the_next_connection_of_the_pool()
    {
        var path = Path.Combine(Path.GetTempPath(), $"goodb_{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={path}";

        try
        {
            for (var unit = 0; unit < 2; unit++)
            {
                await using var connection = new SqliteConnection(connectionString);
                await connection.OpenAsync();
                await using (GoodbSqlite.CreateSession(connection)) { }
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT goodb_int(1), '1.0' = '1' COLLATE goodb_decimal";

                await Assert.That(await command.ExecuteScalarAsync()).IsEqualTo(1L);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    // SQLite refuses to release a savepoint while a write is pending: the statement ends before the rollback.
    [Test]
    public async Task Sqlite_leaves_no_savepoint_behind_a_paused_write()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var caller = await Caller.ConnectAsync(harness, "sqlite");
        await caller.BeginAsync();
        var session = caller.Session();
        await session.JoinOrBeginTransactionAsync();

        var write = new CompiledQuery<int>(
            new PreparedStatement("INSERT INTO caller_note (body) VALUES ('a'), ('b') RETURNING 1"),
            static reader => 1
        );

        var rows = session.QueryAsync(write).GetAsyncEnumerator();
        await rows.MoveNextAsync();

        await session.DisposeAsync();

        await Assert
            .That(async () => await caller.ExecuteAsync("RELEASE goodb_unit_1"))
            .Throws<SqliteException>();

        await rows.DisposeAsync();
        await caller.CommitAsync();
        await Assert.That(await Caller.NotesAsync(harness)).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_connection_that_is_not_open_is_refused(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        await using var session = caller.Session();
        await caller.Connection.CloseAsync();

        var atStatement = await RefusalOf(async () =>
            await session.GetAsync(new WidgetKey(Guid.Empty))
        );
        var atCreation = await RefusalOf(() => Task.FromResult(caller.Session()));

        await Assert.That(atStatement).Contains("not open");
        await Assert.That(atCreation).Contains("not open");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_connection_that_runs_a_reader_is_refused(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        await caller.NoteAsync("one");
        await caller.NoteAsync("two");
        await using var session = caller.Session();
        await using var command = caller.Command("SELECT body FROM caller_note");

        await using (var reader = await command.ExecuteReaderAsync())
        {
            await reader.ReadAsync();

            var atStatement = await RefusalOf(async () =>
                await session.CreateWidget(Guid.NewGuid(), "busy", 1)
            );

            var atCreation = await RefusalOf(() => Task.FromResult(caller.Session()));

            await Assert.That(atStatement).Contains("reader");
            await Assert.That(atCreation).Contains("reader");
        }

        await session.CreateWidget(Guid.NewGuid(), "free", 1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_transaction_of_another_connection_is_refused(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        await using var other = await Caller.OpenAsync(harness, provider);
        await other.BeginAsync();

        await Assert
            .That(() => Over(caller.Connection, other.Transaction!))
            .Throws<ArgumentException>();
    }

    [Test]
    [Arguments("postgres", false)]
    [Arguments("postgres", true)]
    [Arguments("sqlite", false)]
    [Arguments("sqlite", true)]
    public async Task A_transaction_that_ended_is_refused(string provider, bool disposed)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var id = Guid.NewGuid();
        await caller.BeginAsync();
        var transaction = caller.Transaction!;
        await using var session = caller.Session();

        if (disposed)
        {
            await caller.RollbackAsync();
        }
        else
        {
            await transaction.CommitAsync();
        }

        var atStatement = await RefusalOf(async () => await session.CreateWidget(id, "late", 1));

        var atCreation = await RefusalOf(() =>
            Task.FromResult(Over(caller.Connection, transaction))
        );

        await Assert.That(atStatement).Contains("has ended");
        await Assert.That(atCreation).Contains("has ended");
        await Assert.That(await WidgetExists(harness, id)).IsFalse();
    }

    [Test]
    public async Task Sqlite_refuses_a_connection_in_a_transaction_that_was_not_given()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var caller = await Caller.ConnectAsync(harness, "sqlite");
        var connection = (SqliteConnection)caller.Connection;
        await using var session = GoodbSqlite.CreateSession(connection);
        await caller.BeginAsync();

        var atStatement = await RefusalOf(async () =>
            await session.CreateWidget(Guid.NewGuid(), "hidden", 1)
        );

        var atCreation = await RefusalOf(() =>
            Task.FromResult(GoodbSqlite.CreateSession(connection))
        );

        await Assert.That(atStatement).Contains("was not given");
        await Assert.That(atCreation).Contains("was not given");
    }

    [Test]
    public async Task Sqlite_refuses_a_transaction_that_SQLite_rolled_back()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var caller = await Caller.ConnectAsync(harness, "sqlite");
        await caller.ExecuteAsync("CREATE TABLE once (x int UNIQUE ON CONFLICT ROLLBACK)");
        await caller.BeginAsync();
        await using var session = caller.Session();
        await caller.ExecuteAsync("INSERT INTO once VALUES (1)");

        await Assert
            .That(async () => await caller.ExecuteAsync("INSERT INTO once VALUES (1)"))
            .Throws<SqliteException>();

        var refusal = await RefusalOf(async () =>
            await session.CreateWidget(Guid.NewGuid(), "alone", 1)
        );

        await Assert.That(refusal).Contains("rolled");
    }

    // PostgreSQL has no way to be asked, and runs every command in the transaction of the connection.
    [Test]
    public async Task Postgres_runs_inside_a_transaction_that_was_not_given()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var caller = await Caller.ConnectAsync(harness, "postgres");
        var id = Guid.NewGuid();
        await using var session = GoodbPostgres.CreateSession((NpgsqlConnection)caller.Connection);
        await caller.BeginAsync();

        await session.CreateWidget(id, "inside", 1);

        await Assert
            .That(async () => await session.BeginTransactionAsync())
            .Throws<InvalidOperationException>();

        await caller.RollbackAsync();

        await Assert.That(await WidgetExists(harness, id)).IsFalse();
    }

    [Test]
    public async Task Postgres_queries_see_a_setting_of_the_transaction_of_the_caller()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        var (mine, theirs) = (Guid.NewGuid(), Guid.NewGuid());

        await using (var writer = await harness.Factory.OpenSessionAsync())
        {
            await writer.CreateWidget(mine, "acme", 1);
            await writer.CreateWidget(theirs, "other", 1);
        }

        // Row level security does not apply to the owner of the table, nor to a superuser: the role is neither.
        var role = $"tenant_{Guid.NewGuid():N}";

        await harness.ExecuteAsync(
            $"""
            CREATE ROLE {role} NOLOGIN;
            GRANT USAGE ON SCHEMA catalog TO {role};
            GRANT SELECT ON catalog.widget TO {role};
            ALTER TABLE catalog.widget ENABLE ROW LEVEL SECURITY;
            CREATE POLICY by_tenant ON catalog.widget USING (name = current_setting('app.tenant', true));
            """
        );

        await using var caller = await Caller.OpenAsync(harness, "postgres");
        await caller.BeginAsync();
        await caller.ExecuteAsync($"SET LOCAL ROLE {role}");
        await caller.ExecuteAsync("SELECT set_config('app.tenant', 'acme', true)");
        await using var session = caller.Session();

        await Assert.That(await session.GetAsync(new WidgetKey(mine))).IsNotNull();
        await Assert.That(await session.GetAsync(new WidgetKey(theirs))).IsNull();

        await caller.RollbackAsync();
    }

    [Test]
    public async Task Sqlite_puts_its_functions_once_on_a_connection_that_it_did_not_open()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var caller = await Caller.ConnectAsync(harness, "sqlite");

        await using (caller.Session()) { }

        await Assert.That(await caller.ScalarAsync("SELECT goodb_int(1)")).IsEqualTo(1L);

        // Registered again while this reader runs, SQLite would refuse.
        await using (var command = caller.Command("SELECT 1 UNION ALL SELECT 2"))
        await using (var reader = await command.ExecuteReaderAsync())
        {
            await Assert
                .That(await RefusalOf(() => Task.FromResult(caller.Session())))
                .Contains("reader");
        }

        await using (caller.Session()) { }

        await caller.Connection.CloseAsync();
        SqliteConnection.ClearAllPools();
        await caller.Connection.OpenAsync();
        await using (caller.Session()) { }

        await Assert.That(await caller.ScalarAsync("SELECT goodb_int(2)")).IsEqualTo(2L);
    }

    [Test]
    public async Task Sqlite_turns_foreign_keys_on_outside_a_transaction_only()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var caller = await Caller.ConnectAsync(harness, "sqlite");
        await caller.ExecuteAsync("PRAGMA foreign_keys = OFF");
        await caller.BeginAsync();

        var refusal = await RefusalOf(() => Task.FromResult(caller.Session()));

        await Assert.That(refusal).Contains("foreign_keys");
        await caller.RollbackAsync();

        await using (caller.Session()) { }

        await Assert.That(await caller.ScalarAsync("PRAGMA foreign_keys")).IsEqualTo(1L);
    }

    [Test]
    public async Task Sqlite_refuses_a_connection_string_without_foreign_keys()
    {
        await using var connection = new SqliteConnection(
            "Data Source=:memory:;Foreign Keys=False"
        );

        await connection.OpenAsync();

        await Assert.That(() => GoodbSqlite.CreateSession(connection)).Throws<ArgumentException>();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_savepoint_is_logged_as_one(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var log = new RecordedLog();
        await caller.BeginAsync();
        await using var session = caller.Session(log);

        await using (var unit = await session.JoinOrBeginTransactionAsync())
        {
            await session.CreateWidget(Guid.NewGuid(), "kept", 1);
            await unit.CommitAsync();
        }

        await using (await session.JoinOrBeginTransactionAsync()) { }

        await Assert
            .That(log.Entries.Select(x => x.Event.Id))
            .IsEquivalentTo([
                SqlLogEvents.SavepointSet,
                SqlLogEvents.StatementStopped,
                SqlLogEvents.SavepointReleased,
                SqlLogEvents.SavepointSet,
                SqlLogEvents.SavepointRolledBack,
            ]);
    }

    private static async Task UntilAStatementWaitsAsync(ProviderHarness harness)
    {
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        while (
            (
                await harness.RowsAsync(
                    "SELECT count(*) FROM pg_stat_activity "
                        + "WHERE datname = current_database() AND wait_event_type = 'Lock'"
                )
            )[0] == "0"
        )
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), patience.Token);
        }
    }

    private static ISession Over(DbConnection connection, DbTransaction transaction) =>
        connection is NpgsqlConnection postgres
            ? GoodbPostgres.CreateSession(postgres, (NpgsqlTransaction)transaction)
            : GoodbSqlite.CreateSession(
                (SqliteConnection)connection,
                (SqliteTransaction)transaction
            );

    private static async Task LeaveAsync(UnitLeft left, ISession session, ISessionTransaction unit)
    {
        switch (left)
        {
            case UnitLeft.Disposed:
                await unit.DisposeAsync();
                break;

            case UnitLeft.RolledBack:
                await Assert
                    .That(await RefusalOf(async () => await unit.RollbackAsync()))
                    .IsNotEqualTo(NothingRefused);
                break;

            case UnitLeft.Committed:
                await Assert
                    .That(await RefusalOf(async () => await unit.CommitAsync()))
                    .IsNotEqualTo(NothingRefused);
                break;

            default:
                await Assert
                    .That(await RefusalOf(async () => await session.DisposeAsync()))
                    .Contains("nothing of the transaction was saved");
                break;
        }
    }

    private static async Task<string> RefusalOf<T>(Func<Task<T>> call)
    {
        try
        {
            await call();
        }
        catch (InvalidOperationException refusal)
        {
            return refusal.Message;
        }

        return NothingRefused;
    }

    private static async Task<string> RefusalOf(Func<Task> call) =>
        await RefusalOf(async () =>
        {
            await call();

            return true;
        });

    private static async Task<bool> WidgetExists(ProviderHarness harness, Guid id)
    {
        await using var session = await harness.Factory.OpenSessionAsync();

        return await session.GetAsync(new WidgetKey(id)) is not null;
    }

    private static async Task<bool> AuthorExists(ProviderHarness harness, Guid id)
    {
        await using var session = await harness.Factory.OpenSessionAsync();

        return await session.GetAsync(new AuthorKey(id)) is not null;
    }
}
