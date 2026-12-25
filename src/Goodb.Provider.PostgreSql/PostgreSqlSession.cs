using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Provider.PostgreSql.Io;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>An <see cref="IDbSession"/> over an <see cref="NpgsqlConnection"/> and its active transaction, if any.</summary>
internal sealed class PostgreSqlSession(NpgsqlConnection connection) : IDbSession
{
    // "goodb" in ASCII. Every version has to take the same key, so it must not change.
    private const string SchemaLock = "SELECT pg_advisory_xact_lock(444234163298)";

    private NpgsqlTransaction? _transaction;
    private volatile CommitProgress _commit;

    public DialectId Dialect => DialectId.PostgreSql;

    public async ValueTask BeginAsync(CancellationToken cancellationToken = default) =>
        _transaction = await connection
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

    public async ValueTask LockSchemaAsync(CancellationToken cancellationToken = default)
    {
        await using var command = CreateCommand(new PreparedStatement(SchemaLock));

        // The one that holds it may take longer than a statement is given: only the token ends the wait.
        command.CommandTimeout = 0;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask CommitAsync(CancellationToken cancellationToken = default)
    {
        if (_transaction is null)
        {
            return;
        }

        // Refused here: the finally of a second commit would drop the transaction of the first.
        if (
            Interlocked.CompareExchange(ref _commit, CommitProgress.Running, CommitProgress.None)
            != CommitProgress.None
        )
        {
            throw new InvalidOperationException("The transaction is already being committed.");
        }

        try
        {
            await _transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await LeaveCommitAsync().ConfigureAwait(false);
        }
    }

    public async ValueTask RollbackAsync(CancellationToken cancellationToken = default)
    {
        if (_transaction is null)
        {
            return;
        }

        // The driver refuses a rollback while a commit waits. That commit goes on, so the transaction is still the
        // one of this session: dropping it would not undo it. Asked before the call, for the commit may end before the
        // filter below runs.
        var commitIsWaiting = _commit != CommitProgress.None;

        try
        {
            await _transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
        }
        catch when (!commitIsWaiting)
        {
            await EndTransactionAsync().ConfigureAwait(false);
            throw;
        }

        await EndTransactionAsync().ConfigureAwait(false);
    }

    public async ValueTask<int> ExecuteAsync(
        PreparedStatement statement,
        CancellationToken cancellationToken = default
    )
    {
        await using var command = CreateCommand(statement);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async IAsyncEnumerable<TRow> QueryAsync<TRow>(
        PreparedStatement statement,
        RowMaterializer<TRow> materialize,
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        await using var command = CreateCommand(statement);
        await using var reader = await command
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        var fieldReader = new PostgreSqlFieldReader(reader);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return materialize(fieldReader);
        }
    }

    public async ValueTask DisposeAsync()
    {
        // The driver refuses to close a connection while a commit waits on it, and never gives it back to the pool
        // then: that commit closes it when it ends.
        if (
            Interlocked.CompareExchange(
                ref _commit,
                CommitProgress.RunningForADisposedSession,
                CommitProgress.Running
            ) != CommitProgress.None
        )
        {
            return;
        }

        try
        {
            await EndTransactionAsync().ConfigureAwait(false);
        }
        finally
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async ValueTask LeaveCommitAsync()
    {
        try
        {
            await EndTransactionAsync().ConfigureAwait(false);
        }
        finally
        {
            var progress = Interlocked.Exchange(ref _commit, CommitProgress.None);

            if (progress == CommitProgress.RunningForADisposedSession)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    // The driver refuses a command that still points to a completed transaction, so the reference is dropped
    // before the disposal; disposing an active transaction rolls it back.
    private async ValueTask EndTransactionAsync()
    {
        if (_transaction is not { } transaction)
        {
            return;
        }

        _transaction = null;
        await transaction.DisposeAsync().ConfigureAwait(false);
    }

    private NpgsqlCommand CreateCommand(PreparedStatement statement)
    {
        var command = connection.CreateCommand();
        command.CommandText = statement.Sql;
        command.Transaction = _transaction;
        statement.BindParameters?.Invoke(new PostgreSqlParameterWriter(command.Parameters));
        return command;
    }

    private enum CommitProgress
    {
        None,
        Running,
        RunningForADisposedSession,
    }
}
