using System.Diagnostics;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// An enumeration that waits for its next row while the transaction or the unit around it ends. What comes after on the
/// connection is not its own: the driver of PostgreSQL uses one reader object for all the statements of a connection.
/// </summary>
public sealed class PausedEnumerationConformanceTests
{
    private static readonly CompiledQuery<int> Series = Numbers("SELECT generate_series(1, 5)");

    private static readonly CompiledQuery<int> Hundreds = Numbers(
        "SELECT 100 * generate_series(1, 5)"
    );

    // The first rows are sent before the server comes to the one that fails.
    private static readonly CompiledQuery<int> FailsLater = Numbers(
        "SELECT 1 / (50000 - n) FROM generate_series(1, 60000) n"
    );

    public enum Left
    {
        Asked,
        Disposed,
    }

    [Test]
    [Arguments(Left.Asked)]
    [Arguments(Left.Disposed)]
    public async Task Postgres_leaves_alone_a_reader_that_the_application_opened_after_the_unit(
        Left left
    )
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var caller = await Caller.ConnectAsync(harness, "postgres");
        await caller.BeginAsync();
        await using var session = caller.Session();
        var unit = await session.JoinOrBeginTransactionAsync();
        var rows = session.QueryAsync(Series).GetAsyncEnumerator();
        await rows.MoveNextAsync();
        await unit.DisposeAsync();

        await using var command = caller.Command("SELECT 100 * generate_series(1, 5)");
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        await LeaveAsync(rows, left);

        var others = new List<int>();

        while (await reader.ReadAsync())
        {
            others.Add(reader.GetInt32(0));
        }

        await Assert.That(string.Join(",", others)).IsEqualTo("200,300,400,500");
    }

    [Test]
    [Arguments(Left.Asked)]
    [Arguments(Left.Disposed)]
    public async Task Postgres_leaves_alone_a_query_of_the_session_that_began_after_the_transaction(
        Left left
    )
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        var transaction = await session.BeginTransactionAsync();
        var rows = session.QueryAsync(Series).GetAsyncEnumerator();
        await rows.MoveNextAsync();
        await transaction.DisposeAsync();

        await using var next = session.QueryAsync(Hundreds).GetAsyncEnumerator();
        await next.MoveNextAsync();
        await LeaveAsync(rows, left);

        var others = new List<int>();

        while (await next.MoveNextAsync())
        {
            others.Add(next.Current);
        }

        await Assert.That(string.Join(",", others)).IsEqualTo("200,300,400,500");
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task Postgres_leaves_alone_a_reader_that_the_application_opened_after_its_transaction(
        bool hasUnit,
        bool leavesTheRows
    )
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var caller = await Caller.ConnectAsync(harness, "postgres");
        await caller.BeginAsync();
        var session = caller.Session();
        var unit = hasUnit ? await session.JoinOrBeginTransactionAsync() : null;
        var rows = session.QueryAsync(Series).GetAsyncEnumerator();
        await rows.MoveNextAsync();
        await caller.AbandonAsync();

        await using var command = caller.Command("SELECT 100 * generate_series(1, 5)");
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();

        if (leavesTheRows)
        {
            await rows.DisposeAsync();
        }

        if (unit is not null)
        {
            await unit.DisposeAsync();
        }

        await session.DisposeAsync();

        var others = new List<int>();

        while (await reader.ReadAsync())
        {
            others.Add(reader.GetInt32(0));
        }

        await Assert.That(string.Join(",", others)).IsEqualTo("200,300,400,500");
    }

    // The rows that nobody asked for are read when the unit ends, and one of them fails. The unit can still be undone.
    [Test]
    public async Task Postgres_undoes_a_unit_alone_when_the_rest_of_its_rows_fails()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var caller = await Caller.ConnectAsync(harness, "postgres");
        await caller.BeginAsync();
        await caller.NoteAsync("before");
        await using var session = caller.Session();

        await using (await session.JoinOrBeginTransactionAsync())
        {
            await caller.NoteAsync("inside");
            var rows = session.QueryAsync(FailsLater).GetAsyncEnumerator();
            await rows.MoveNextAsync();
        }

        await caller.NoteAsync("after");
        await caller.CommitAsync();

        await Assert
            .That(string.Join(",", await Caller.NotesAsync(harness)))
            .IsEqualTo("after,before");
    }

    // SQLite refuses to release a savepoint while a write is pending, and the one who could end it is the one that waits.
    [Test]
    public async Task Sqlite_refuses_at_once_the_commit_of_a_unit_inside_a_paused_write()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var caller = await Caller.ConnectAsync(harness, "sqlite");
        await caller.BeginAsync();
        await using var session = caller.Session();
        var unit = await session.JoinOrBeginTransactionAsync();

        var write = Numbers("INSERT INTO caller_note (body) VALUES ('a'), ('b') RETURNING 1");
        var rows = session.QueryAsync(write).GetAsyncEnumerator();
        await rows.MoveNextAsync();

        var started = Stopwatch.GetTimestamp();

        await Assert.That(async () => await unit.CommitAsync()).Throws<SqliteException>();
        await Assert.That(Stopwatch.GetElapsedTime(started)).IsLessThan(TimeSpan.FromSeconds(10));

        await unit.DisposeAsync();
        await rows.DisposeAsync();
        await caller.CommitAsync();
        await Assert.That(await Caller.NotesAsync(harness)).IsEmpty();
    }

    private static async Task LeaveAsync(IAsyncEnumerator<int> rows, Left left)
    {
        if (left == Left.Asked)
        {
            await Assert
                .That(async () => await rows.MoveNextAsync())
                .Throws<InvalidOperationException>();
        }

        await rows.DisposeAsync();
    }

    private static CompiledQuery<int> Numbers(string sql) =>
        new(new PreparedStatement(sql), static reader => reader.GetValue<int>(0));
}
