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

    private CallersConnection(NpgsqlConnection connection, NpgsqlTransaction? transaction)
    {
        _connection = connection;
        Transaction = transaction;
    }

    public NpgsqlTransaction? Transaction { get; }

    public TransactionOwner Owner =>
        Transaction is null ? TransactionOwner.Session : TransactionOwner.Caller;

    public bool IsOpen => _connection.State == ConnectionState.Open;

    /// <summary>Whether nothing more can be done in the transaction, closed connections included.</summary>
    public bool HasEnded => !IsOpen || (Transaction is { } transaction && IsCompleted(transaction));

    private bool IsBusy =>
        (_connection.FullState & (ConnectionState.Executing | ConnectionState.Fetching)) != 0;

    /// <param name="isReading">Whether the reader that runs is one of the session, which the driver deals with.</param>
    /// <exception cref="InvalidOperationException">Nothing can be sent.</exception>
    public void ThrowIfUnusable(bool isReading)
    {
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

    public static CallersConnection Adopt(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction
    )
    {
        var callers = new CallersConnection(connection, transaction);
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
