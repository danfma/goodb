using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A second call on a SQLite session while another one of it has not ended. A session is not for that: the
/// second call has to say so, and must not take anything from the first.
/// </summary>
[Arguments(false)]
[Arguments(true)]
public sealed class SqliteConcurrentCallTests(bool logged)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    public enum SecondCall
    {
        Write,
        WriteThatStartsWithWith,
        Read,
        Begin,
        Commit,
    }

    private static PreparedStatement RestockAll =>
        new("UPDATE \"catalog.widget\" SET quantity = 7 RETURNING quantity");

    private static PreparedStatement RestockUncounted =>
        new("UPDATE \"catalog.widget\" SET quantity = 7");

    // Run inside the transaction of the first write, a second one would be undone with it after reporting success.
    [Test]
    [Arguments(SecondCall.Write)]
    [Arguments(SecondCall.WriteThatStartsWithWith)]
    [Arguments(SecondCall.Read)]
    [Arguments(SecondCall.Begin)]
    [Arguments(SecondCall.Commit)]
    public async Task Session_in_the_middle_of_a_write_refuses_another_call(SecondCall second)
    {
        await using var database = await SqliteFileDatabase.CreateAsync(logged: logged);
        var id = Guid.NewGuid();
        await database.SeedAsync(id);
        await using var session = await database.DataSource.OpenAsync();
        using var reached = new ManualResetEventSlim();
        using var goOn = new ManualResetEventSlim();

        // The row is read between the BEGIN and the COMMIT of the write, so the write stops there.
        var writing = OnItsOwnThread(async () =>
        {
            await foreach (
                var _ in session.QueryAsync(
                    new AdmittedStatement(RestockAll),
                    row =>
                    {
                        reached.Set();
                        goOn.Wait(Patience);
                        return row.GetValue<int>(0);
                    }
                )
            ) { }
        });

        await Assert.That(reached.Wait(Patience)).IsTrue();

        // On a thread of its own too: one of the pool may come only when the write has stopped waiting. A write that the
        // session does not know as one is refused only then, as it waits for the connection first.
        var calling = OnItsOwnThread(async () =>
        {
            try
            {
                await CallAsync(session, second);
            }
            finally
            {
                goOn.Set();
            }
        });

        await Assert.That(async () => await calling).Throws<InvalidOperationException>();
        await writing;

        await Assert.That(await database.QuantityOfAsync(id)).IsEqualTo(7);
    }

    [Test]
    [Arguments(SecondCall.Write)]
    [Arguments(SecondCall.Begin)]
    [Arguments(SecondCall.Commit)]
    public async Task Session_that_is_waiting_to_begin_refuses_another_call(SecondCall second)
    {
        await using var database = await SqliteFileDatabase.CreateAsync(logged: logged);
        await database.SeedAsync(Guid.NewGuid());
        await using var holder = await database.DataSource.OpenAsync();
        await using var session = await database.DataSource.OpenAsync();
        await holder.BeginAsync();
        var beginning = session.BeginAsync().AsTask();

        try
        {
            using var patience = new CancellationTokenSource(Patience);

            await Assert
                .That(async () => await CallAsync(session, second, patience.Token))
                .Throws<InvalidOperationException>();
        }
        finally
        {
            await holder.RollbackAsync();
        }

        await beginning;
    }

    [Test]
    public async Task Session_in_a_transaction_refuses_to_begin_another()
    {
        await using var database = await SqliteFileDatabase.CreateAsync(logged: logged);
        var id = Guid.NewGuid();
        await database.SeedAsync(id);
        await using var session = await database.DataSource.OpenAsync();
        await session.BeginAsync();

        await session.ExecuteAsync(
            new AdmittedStatement(new("UPDATE \"catalog.widget\" SET quantity = 7"))
        );

        await Assert
            .That(async () => await session.BeginAsync())
            .Throws<InvalidOperationException>();

        await session.CommitAsync();
        await Assert.That(await database.QuantityOfAsync(id)).IsEqualTo(7);
    }

    // The dispose ends the transaction too: what the session remembers of it must not answer for a later call.
    [Test]
    public async Task Session_disposed_in_a_transaction_gives_the_disposed_error()
    {
        await using var database = await SqliteFileDatabase.CreateAsync(logged: logged);
        var session = await database.DataSource.OpenAsync();
        await session.BeginAsync();
        await session.DisposeAsync();

        await Assert.That(async () => await session.BeginAsync()).Throws<ObjectDisposedException>();

        await Assert
            .That(async () => await session.CommitAsync())
            .Throws<ObjectDisposedException>();

        await Assert.That(async () => await session.RollbackAsync()).ThrowsNothing();
    }

    // The connection is not safe for two threads. A dispose lands somewhere else in the wait each time: none of
    // those places may give another error than the one for a disposed session.
    [Test]
    [NotInParallel]
    public async Task Disposing_a_session_at_any_point_of_a_wait_gives_the_disposed_error()
    {
        await using var database = await SqliteFileDatabase.CreateAsync("Pooling=False", logged);
        await database.SeedAsync(Guid.NewGuid());
        await using var reading = await database.HoldReadLockAsync();
        var failures = new HashSet<string>();

        for (var time = 0; time < 2000; time++)
        {
            var session = await database.DataSource.OpenAsync();

            var writing = Task.Run(async () =>
                await session.ExecuteAsync(new AdmittedStatement(RestockUncounted))
            );

            Thread.SpinWait(Random.Shared.Next(20_000));
            await session.DisposeAsync();
            failures.Add((await FailureOfAsync(writing))?.GetType().Name ?? "none");
        }

        await Assert.That(failures).IsEquivalentTo([nameof(ObjectDisposedException)]);
    }

    // A dispose that rolls back between the BEGIN of a write and its statement would leave the statement to commit
    // on its own. The parameters of a statement are bound between the two.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Disposing_a_session_waits_for_the_statement_of_a_write(bool inTransaction)
    {
        await using var database = await SqliteFileDatabase.CreateAsync(logged: logged);
        var id = Guid.NewGuid();
        await database.SeedAsync(id);
        var session = await database.DataSource.OpenAsync();
        using var reached = new ManualResetEventSlim();
        using var disposeCalled = new ManualResetEventSlim();
        using var goOn = new ManualResetEventSlim();
        var toldToGoOn = false;

        if (inTransaction)
        {
            await session.BeginAsync();
        }

        var statement = new PreparedStatement(
            "UPDATE \"catalog.widget\" SET quantity = 7",
            _ =>
            {
                reached.Set();
                toldToGoOn = goOn.Wait(Patience);
            }
        );

        var writing = OnItsOwnThread(async () =>
            await session.ExecuteAsync(new AdmittedStatement(statement))
        );

        await Assert.That(reached.Wait(Patience)).IsTrue();

        var disposing = OnItsOwnThread(async () =>
        {
            disposeCalled.Set();
            await session.DisposeAsync();
        });

        // Not after an await: its continuation would need a thread of the pool, which may come only when the statement
        // has stopped waiting.
        var disposedMeanwhile = await Task.Factory.StartNew(
            () =>
            {
                disposeCalled.Wait(Patience);
                Thread.Sleep(TimeSpan.FromMilliseconds(500));
                var disposed = disposing.IsCompleted;
                goOn.Set();

                return disposed;
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default
        );

        await disposing;
        var failure = await FailureOfAsync(writing);

        await Assert
            .That(toldToGoOn)
            .IsTrue()
            .Because("the test was too late: the statement ended before it was told to go on");

        await Assert.That(disposedMeanwhile).IsFalse();

        // The dispose may come before the commit or after it: the call says which.
        if (!inTransaction && failure is null)
        {
            await Assert.That(await database.QuantityOfAsync(id)).IsEqualTo(7);
        }
        else
        {
            await Assert.That(await database.QuantityOfAsync(id)).IsEqualTo(1);
        }

        if (failure is not null)
        {
            await Assert.That(failure).IsTypeOf<ObjectDisposedException>();
        }
    }

    // The parameters are bound between the call and its statement: what another thread may do there is done here by
    // the binder itself. Going on, the statement would commit on its own after the rollback, or run inside a
    // transaction its caller does not know of.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Statement_does_not_run_once_the_transaction_of_its_call_changed(
        bool inTransaction
    )
    {
        await using var database = await SqliteFileDatabase.CreateAsync(logged: logged);
        var id = Guid.NewGuid();
        await database.SeedAsync(id);
        await using var session = await database.DataSource.OpenAsync();

        if (inTransaction)
        {
            await session.BeginAsync();
        }

        var change = () => inTransaction ? session.RollbackAsync() : session.BeginAsync();

        var statement = new PreparedStatement(
            "WITH unused AS (SELECT 1) UPDATE \"catalog.widget\" SET quantity = 7 RETURNING quantity",
            _ => change().AsTask().GetAwaiter().GetResult()
        );

        var enumeration = async () =>
        {
            await foreach (
                var _ in session.QueryAsync(new AdmittedStatement(statement), static row => 0)
            ) { }
        };

        await Assert.That(enumeration).Throws<InvalidOperationException>();
        await session.RollbackAsync();
        await Assert.That(await database.QuantityOfAsync(id)).IsEqualTo(1);
    }

    private static async Task<Exception?> FailureOfAsync(Task call)
    {
        try
        {
            await call;
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    // What stops in the middle holds its thread: one of the pool may not be free for it while other tests run.
    private static Task OnItsOwnThread(Func<Task> call) =>
        Task
            .Factory.StartNew(
                call,
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default
            )
            .Unwrap();

    private static async Task CallAsync(
        IDbSession session,
        SecondCall call,
        CancellationToken cancellationToken = default
    )
    {
        const string update = "UPDATE \"catalog.widget\" SET name = 'second'";

        switch (call)
        {
            case SecondCall.Write:
                await session.ExecuteAsync(new AdmittedStatement(new(update)), cancellationToken);
                break;
            case SecondCall.WriteThatStartsWithWith:
                await session.ExecuteAsync(
                    new AdmittedStatement(new($"WITH unused AS (SELECT 1) {update}")),
                    cancellationToken
                );

                break;
            case SecondCall.Read:
                await foreach (
                    var _ in session.QueryAsync(
                        new AdmittedStatement(new("SELECT quantity FROM \"catalog.widget\"")),
                        static row => row.GetValue<int>(0),
                        cancellationToken
                    )
                ) { }

                break;
            case SecondCall.Commit:
                await session.CommitAsync(cancellationToken);
                break;
            default:
                await session.BeginAsync(cancellationToken);
                break;
        }
    }
}
