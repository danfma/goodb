using System.Data;

namespace Goodb.Abstractions.Sessions;

/// <summary>
/// What a transaction that the session begins is asked for. See
/// <see cref="ISession.BeginTransactionAsync(SessionTransactionOptions, CancellationToken)"/>.
/// </summary>
public sealed record SessionTransactionOptions
{
    /// <summary>
    /// What the transaction sees of the others: <see cref="IsolationLevel.ReadCommitted"/>,
    /// <see cref="IsolationLevel.RepeatableRead"/> or <see cref="IsolationLevel.Serializable"/>. Left out, it is that of a
    /// transaction without options.
    /// </summary>
    /// <remarks>
    /// On PostgreSQL several queries read one moment from <see cref="IsolationLevel.RepeatableRead"/> on, which is that of
    /// the first query. On SQLite a transaction is serializable, which meets each of the three.
    /// <para>
    /// A conflict with another transaction is the exception of the driver, as <c>40001</c> of PostgreSQL. Nothing is tried
    /// again: roll back and run the whole unit of work again.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">It is another level.</exception>
    public IsolationLevel? Isolation
    {
        get;
        init
        {
            if (
                value
                is not (
                    null
                    or IsolationLevel.ReadCommitted
                    or IsolationLevel.RepeatableRead
                    or IsolationLevel.Serializable
                )
            )
            {
                throw new ArgumentException(
                    $"A transaction of a session has no isolation level '{value}'. There are ReadCommitted, "
                        + "RepeatableRead and Serializable.",
                    nameof(value)
                );
            }

            field = value;
        }
    }

    /// <summary>
    /// Whether the database refuses every write in the transaction, with the exception of the driver. The transaction
    /// cannot be committed after one.
    /// </summary>
    /// <remarks>
    /// On PostgreSQL it takes one round trip, and a query that locks rows is refused too; a temporary table can still be
    /// written. On SQLite the transaction does
    /// not take the write lock, and so waits for no writer when it begins.
    /// </remarks>
    public bool IsReadOnly { get; init; }
}
