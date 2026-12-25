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
public sealed class SqliteConcurrentCallTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    public enum SecondCall
    {
        Write,
        WriteThatStartsWithWith,
        Read,
        Begin,
    }

    private static PreparedStatement RestockAll =>
        new("UPDATE \"catalog.widget\" SET quantity = 7 RETURNING quantity");

    // Run inside the transaction of the first write, a second one would be undone with it after reporting success.
    [Test]
    [Arguments(SecondCall.Write)]
    [Arguments(SecondCall.WriteThatStartsWithWith)]
    [Arguments(SecondCall.Read)]
    [Arguments(SecondCall.Begin)]
    public async Task Session_in_the_middle_of_a_write_refuses_another_call(SecondCall second)
    {
        await using var database = await SqliteFileDatabase.CreateAsync();
        var id = Guid.NewGuid();
        await database.SeedAsync(id);
        await using var session = await database.DataSource.OpenAsync();
        using var reached = new ManualResetEventSlim();
        using var goOn = new ManualResetEventSlim();

        // The row is read between the BEGIN and the COMMIT of the write, so the write stops there.
        var writing = Task.Run(async () =>
        {
            await foreach (
                var _ in session.QueryAsync(
                    RestockAll,
                    row =>
                    {
                        reached.Set();
                        goOn.Wait(Patience);
                        return row.GetValue<int>(0);
                    }
                )
            ) { }
        });

        reached.Wait(Patience);

        try
        {
            await Assert
                .That(async () => await CallAsync(session, second))
                .Throws<InvalidOperationException>();
        }
        finally
        {
            goOn.Set();
        }

        await writing;
        await Assert.That(await database.QuantityOfAsync(id)).IsEqualTo(7);
    }

    [Test]
    [Arguments(SecondCall.Write)]
    [Arguments(SecondCall.Begin)]
    public async Task Session_that_is_waiting_to_begin_refuses_another_call(SecondCall second)
    {
        await using var database = await SqliteFileDatabase.CreateAsync();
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
        await using var database = await SqliteFileDatabase.CreateAsync();
        var id = Guid.NewGuid();
        await database.SeedAsync(id);
        await using var session = await database.DataSource.OpenAsync();
        await session.BeginAsync();
        await session.ExecuteAsync(new("UPDATE \"catalog.widget\" SET quantity = 7"));

        await Assert
            .That(async () => await session.BeginAsync())
            .Throws<InvalidOperationException>();

        await session.CommitAsync();
        await Assert.That(await database.QuantityOfAsync(id)).IsEqualTo(7);
    }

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
                await session.ExecuteAsync(new(update), cancellationToken);
                break;
            case SecondCall.WriteThatStartsWithWith:
                await session.ExecuteAsync(
                    new($"WITH unused AS (SELECT 1) {update}"),
                    cancellationToken
                );

                break;
            case SecondCall.Read:
                await foreach (
                    var _ in session.QueryAsync(
                        new("SELECT quantity FROM \"catalog.widget\""),
                        static row => row.GetValue<int>(0),
                        cancellationToken
                    )
                ) { }

                break;
            default:
                await session.BeginAsync(cancellationToken);
                break;
        }
    }
}
