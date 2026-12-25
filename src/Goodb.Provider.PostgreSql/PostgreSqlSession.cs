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
    private bool _isCommitting;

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
        if (_isCommitting)
        {
            throw new InvalidOperationException("The transaction is already being committed.");
        }

        _isCommitting = true;

        try
        {
            await _transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _isCommitting = false;
            await EndTransactionAsync().ConfigureAwait(false);
        }
    }

    public async ValueTask RollbackAsync(CancellationToken cancellationToken = default)
    {
        if (_transaction is null)
        {
            return;
        }

        // The driver refuses a rollback while a commit waits. That commit goes on, so the transaction is still the
        // one of this session: dropping it would not undo it.
        try
        {
            await _transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
        }
        catch when (!_isCommitting)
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

    private NpgsqlCommand CreateCommand(PreparedStatement statement)
    {
        var command = connection.CreateCommand();
        command.CommandText = statement.Sql;
        command.Transaction = _transaction;
        statement.BindParameters?.Invoke(new PostgreSqlParameterWriter(command.Parameters));
        return command;
    }
}
