using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Provider.Sqlite.Io;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>An <see cref="IDbSession"/> over a <see cref="SqliteConnection"/> and its active transaction, if any.</summary>
internal sealed class SqliteSession(SqliteConnection connection) : IDbSession
{
    private SqliteTransaction? _transaction;

    public DialectId Dialect => DialectId.Sqlite;

    // Immediate, not deferred: the write lock is taken at the start, where it can be waited for. Two deferred
    // transactions that read and then write block each other in a way no wait solves.
    public async ValueTask BeginAsync(CancellationToken cancellationToken = default) =>
        _transaction = await new LockWait(connection)
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

    public async ValueTask CommitAsync(CancellationToken cancellationToken = default)
    {
        if (_transaction is null)
        {
            return;
        }

        try
        {
            await new LockWait(connection)
                .CommitAsync(_transaction, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            await EndTransactionAsync().ConfigureAwait(false);
        }
    }

    public async ValueTask RollbackAsync(CancellationToken cancellationToken = default)
    {
        if (_transaction is null)
        {
            return;
        }

        try
        {
            await _transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await EndTransactionAsync().ConfigureAwait(false);
        }
    }

    public async ValueTask<int> ExecuteAsync(
        PreparedStatement statement,
        CancellationToken cancellationToken = default
    ) =>
        CommitsOnItsOwn(statement)
            ? await CommitWhenFreeAsync(
                    () => CountAsync(statement, cancellationToken),
                    cancellationToken
                )
                .ConfigureAwait(false)
            : await CountAsync(statement, cancellationToken).ConfigureAwait(false);

    // A read is handed to the driver as it is, with no iterator of its own around it.
    public IAsyncEnumerable<TRow> QueryAsync<TRow>(
        PreparedStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken = default
    ) =>
        IsWrite(statement.Sql)
            ? WriteAsync(statement, materialize, cancellationToken)
            : StreamAsync(statement, materialize, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        try
        {
            await EndTransactionAsync().ConfigureAwait(false);
        }
        finally
        {
            await connection.DisposeAsync().ConfigureAwait(false);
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

    // SQLite would commit a write outside a transaction when its statement ends, and a statement with RETURNING
    // ends when it is reset, where nothing waits for the readers. So the write gets a transaction of its own.
    private bool CommitsOnItsOwn(PreparedStatement statement) =>
        _transaction is null && IsWrite(statement.Sql);

    private async ValueTask<TResult> CommitWhenFreeAsync<TResult>(
        Func<ValueTask<TResult>> write,
        CancellationToken cancellationToken
    )
    {
        var wait = new LockWait(connection);
        await wait.ExecuteAsync("BEGIN IMMEDIATE", cancellationToken).ConfigureAwait(false);

        try
        {
            var result = await write().ConfigureAwait(false);
            await wait.ExecuteAsync("COMMIT", cancellationToken).ConfigureAwait(false);

            return result;
        }
        catch
        {
            RollBackUnlessSqliteDid();
            throw;
        }
    }

    // Some errors end the transaction by themselves. The result is not looked at: the error that brought us here
    // is the one the caller has to see.
    private void RollBackUnlessSqliteDid()
    {
        if (raw.sqlite3_get_autocommit(connection.Handle) == 0)
        {
            raw.sqlite3_exec(connection.Handle, "ROLLBACK");
        }
    }

    private async ValueTask<int> CountAsync(
        PreparedStatement statement,
        CancellationToken cancellationToken
    )
    {
        await using var command = CreateCommand(statement);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    // Outside a transaction the rows of a write are all read before it commits, and given only after it did. Which
    // of the two it is, is decided here: when the enumeration starts, not when the query was created.
    private async IAsyncEnumerable<TRow> WriteAsync<TRow>(
        PreparedStatement statement,
        RowMaterializer<TRow> materialize,
        [EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        var rows = StreamAsync(statement, materialize, cancellationToken);

        if (_transaction is not null)
        {
            await foreach (var row in rows.ConfigureAwait(false))
            {
                yield return row;
            }

            yield break;
        }

        var written = await CommitWhenFreeAsync(() => ReadAllAsync(rows), cancellationToken)
            .ConfigureAwait(false);

        foreach (var row in written)
        {
            yield return row;
        }
    }

    private async IAsyncEnumerable<TRow> StreamAsync<TRow>(
        PreparedStatement statement,
        RowMaterializer<TRow> materialize,
        [EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        await using var command = CreateCommand(statement);
        await using var reader = (SqliteDataReader)
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var fieldReader = new SqliteFieldReader(reader);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return materialize(fieldReader);
        }
    }

    private static async ValueTask<List<TRow>> ReadAllAsync<TRow>(IAsyncEnumerable<TRow> rows)
    {
        var all = new List<TRow>();

        await foreach (var row in rows.ConfigureAwait(false))
        {
            all.Add(row);
        }

        return all;
    }

    // The writes the generator renders start with their verb. SQL written by hand that starts otherwise, with a
    // comment or WITH, is left to the driver.
    private static bool IsWrite(string sql)
    {
        var text = sql.AsSpan().TrimStart();

        return text.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("DELETE", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("REPLACE", StringComparison.OrdinalIgnoreCase);
    }

    private SqliteCommand CreateCommand(PreparedStatement statement)
    {
        var command = connection.CreateCommand();
        command.CommandText = statement.Sql;
        command.Transaction = _transaction;
        statement.BindParameters?.Invoke(new SqliteParameterWriter(command.Parameters));
        return command;
    }
}
