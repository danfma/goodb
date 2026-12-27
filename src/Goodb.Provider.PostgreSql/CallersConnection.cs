using System.Data;
using Goodb.Core.Persistence;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// A connection that the application opened, with its transaction when it has one: what has to hold before anything is
/// sent over it.
/// </summary>
internal sealed class CallersConnection
{
    private readonly NpgsqlConnection _connection;

    private readonly AppliedSettings? _values;

    private InvalidOperationException? _closedOverUnit;

    private CallersConnection(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        AppliedSettings? values
    )
    {
        _connection = connection;
        Transaction = transaction;
        _values = values;
    }

    public NpgsqlTransaction? Transaction { get; }

    /// <summary>Whether the session was given session values, which the application applies (067).</summary>
    public bool HoldsValues => _values is not null;

    public bool IsOpen => _connection.State == ConnectionState.Open;

    /// <summary>Whether nothing more can be done in the transaction, closed connections included.</summary>
    public bool HasEnded => !IsOpen || (Transaction is { } transaction && IsCompleted(transaction));

    private bool IsBusy =>
        (_connection.FullState & (ConnectionState.Executing | ConnectionState.Fetching)) != 0;

    public SavepointName NextSavepointName() => SavepointName.NextOf(_connection);

    /// <param name="isReading">Whether the reader that runs is one of the session, which the driver deals with.</param>
    /// <exception cref="InvalidOperationException">Nothing can be sent.</exception>
    public void ThrowIfUnusable(bool isReading)
    {
        if (_closedOverUnit is { } closed)
        {
            throw closed;
        }

        if (!IsOpen)
        {
            throw new InvalidOperationException("The connection is not open.");
        }

        if (!isReading && IsBusy)
        {
            throw new InvalidOperationException(
                "The connection is running a reader or a command. Finish it first."
            );
        }

        if (Transaction is { } transaction && IsCompleted(transaction))
        {
            throw new InvalidOperationException(
                "The transaction of the session has ended. Dispose the session with its transaction."
            );
        }
    }

    /// <summary>Compares the session values with those that the transaction has now (067).</summary>
    /// <exception cref="InvalidOperationException">One is missing or different.</exception>
    public ValueTask EnsureValuesAppliedAsync(CancellationToken cancellationToken) =>
        _values?.EnsureAppliedAsync(_connection, Transaction, cancellationToken) ?? default;

    /// <summary>
    /// Closes the connection, which ends its transaction with nothing saved, and says so by throwing. The transaction
    /// cannot just be rolled back: what the application sends after it would then commit on its own.
    /// </summary>
    /// <param name="cause">What kept the unit from being rolled back.</param>
    /// <exception cref="InvalidOperationException">Always.</exception>
    public async ValueTask CloseOverUnitAsync(Exception cause)
    {
        _closedOverUnit = new InvalidOperationException(
            "A unit could not be rolled back, as when a reader of the application still runs or its savepoint is "
                + "gone. Goodb closed the connection, so that nothing of the transaction was saved. Dispose the "
                + "transaction and the session, and run the whole unit of work again.",
            cause
        );

        await _connection.CloseAsync().ConfigureAwait(false);

        throw _closedOverUnit;
    }

    public static CallersConnection Adopt(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        AppliedSettings? values
    )
    {
        var callers = new CallersConnection(connection, transaction, values);
        callers.ThrowIfUnusable(isReading: false);

        if (transaction is not null && transaction.Connection != connection)
        {
            throw new ArgumentException(
                "The transaction is one of another connection.",
                nameof(transaction)
            );
        }

        return callers;
    }

    // The only public member that asks the driver, which sends nothing for it.
    private static bool IsCompleted(NpgsqlTransaction transaction)
    {
        try
        {
            _ = transaction.IsolationLevel;

            return false;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }
}
