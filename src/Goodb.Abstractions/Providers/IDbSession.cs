using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;

namespace Goodb.Abstractions.Providers;

/// <summary>Driver port: a connection executing prebuilt statements, inside a transaction once one is begun.</summary>
/// <remarks>
/// A session runs one call at a time: finish a call, the enumeration of a query included, before the next one, and
/// open another session for work that runs at the same time. A provider may refuse a second call. See
/// <see cref="RollbackAsync"/> for the rollback of a commit that waits.
/// <para>
/// Disposing is taken at any time, also while a call has not ended, as that of a caller who stopped waiting. The session
/// takes no further statement, and the provider closes its connection no later than when the running call ends. Whether
/// a commit that waits goes on or is given up depends on the provider; its result says which. A commit called
/// after the disposal throws. A rollback called then has nothing left to do, and a provider may refuse it while the
/// abandoned call still runs.
/// </para>
/// <para>
/// A session over a connection of the application (051) leaves that connection open when it is disposed. In a
/// transaction of the application, what <see cref="BeginAsync(CancellationToken)"/> begins is a savepoint:
/// <see cref="CommitAsync"/> releases it and <see cref="RollbackAsync"/> rolls back to it, and the transaction goes on.
/// A savepoint that cannot be rolled back, as PostgreSQL takes no rollback while a reader of the application runs, is
/// never left for a commit to keep: the provider ends the whole transaction with nothing saved, by closing the
/// connection if it has to, and the call that finds it out throws <see cref="InvalidOperationException"/>.
/// </para>
/// </remarks>
public interface IDbSession : IAsyncDisposable
{
    /// <summary>The dialect this session executes — generated code selects its SQL variant by this (005 FR-003).</summary>
    DialectId Dialect { get; }

    /// <summary>
    /// Whether the database holds the policy of a table (041). One that does not is refused the tables whose policy has to
    /// hold everywhere. One that does is also sent statements whose tables are left to the role of the connection, and has
    /// to refuse them there for any other role: see <see cref="AdmittedStatement.TablesLeftToRole"/> (065).
    /// </summary>
    bool HoldsPolicies { get; }

    /// <summary>
    /// Whether the session runs in a transaction that the application began and ends (051). <see cref="BeginAsync(CancellationToken)"/> then
    /// sets a savepoint in it, and what is not begun runs in it too.
    /// </summary>
    bool InCallersTransaction { get; }

    /// <summary>Begins a transaction that the following statements run inside. Without one, each commits on its own.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the transaction has begun.</returns>
    ValueTask BeginAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Begins a transaction as <see cref="BeginAsync(CancellationToken)"/> does, with what the options ask for. The
    /// database refuses what it is told to refuse: a provider that cannot have it do so throws, and begins nothing.
    /// </summary>
    /// <param name="options">The isolation level, which the database has to meet or exceed, and whether writes are refused.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the transaction has begun.</returns>
    /// <exception cref="InvalidOperationException">
    /// The session runs in a transaction of the application, where what is begun is a savepoint.
    /// </exception>
    ValueTask BeginAsync(
        SessionTransactionOptions options,
        CancellationToken cancellationToken = default
    );

    /// <summary>Sets a savepoint inside the transaction, or the savepoint, that <see cref="BeginAsync(CancellationToken)"/> began.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What releases it, or rolls back to it.</returns>
    /// <exception cref="InvalidOperationException">Nothing was begun.</exception>
    ValueTask<IDbCheckpoint> SetCheckpointAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Waits for any other schema change of this database and holds off the next until the active transaction
    /// ends. It is the first statement of a transaction that changes the schema. A database that lets one
    /// transaction write at a time, as SQLite, needs nothing here.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the schema is this transaction's to change.</returns>
    ValueTask LockSchemaAsync(CancellationToken cancellationToken = default);

    /// <summary>Commits the active transaction, if any, and ends it.</summary>
    /// <remarks>
    /// After a statement of the transaction failed, call <see cref="RollbackAsync"/> instead: a database may answer
    /// the commit with a rollback that the driver reports as success.
    /// </remarks>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when committed.</returns>
    /// <exception cref="InvalidOperationException">
    /// Another commit of this transaction still waits; the transaction stays with that one. Or a rollback gave this
    /// commit up while it waited.
    /// </exception>
    /// <exception cref="System.Data.Common.DbException">
    /// The database refused the commit, or did not answer it; the transaction has ended then, and committing again says
    /// nothing about it.
    /// </exception>
    /// <exception cref="Sessions.LostTransactionException">
    /// The connection was already known to have fallen, so the commit was not sent and nothing was committed. Committing
    /// again throws this again, until <see cref="RollbackAsync"/> ends the transaction.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The session was disposed, and this call committed nothing. The transaction was rolled back, unless a commit called
    /// before the disposal had ended or still runs: the result of that one says what was kept.
    /// </exception>
    ValueTask CommitAsync(CancellationToken cancellationToken = default);

    /// <summary>Rolls back the active transaction, if any, and ends it.</summary>
    /// <remarks>
    /// A rollback gives up a commit that waits for a lock, and that commit then fails, unless it had already won.
    /// Not every provider takes this second call: one that refuses it throws the exception of its driver, and the
    /// commit goes on. The transaction then stays active until that commit ends it.
    /// </remarks>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when rolled back.</returns>
    /// <exception cref="ObjectDisposedException">
    /// The session was disposed, and a call of it that has not ended keeps the transaction until it does.
    /// </exception>
    ValueTask RollbackAsync(CancellationToken cancellationToken = default);

    /// <summary>Executes a query and streams materialized rows without boxing.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="statement">The statement, as admitted.</param>
    /// <param name="materialize">The generated row materializer.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>An async stream of materialized rows.</returns>
    /// <exception cref="InvalidOperationException">
    /// The transaction ended while its rows were read, where the database cannot go on with them, as PostgreSQL.
    /// </exception>
    IAsyncEnumerable<TRow> QueryAsync<TRow>(
        AdmittedStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken = default
    );

    /// <summary>Executes a query and reads every materialized row into a list without boxing or copying.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="statement">The statement, as admitted.</param>
    /// <param name="materialize">The generated row materializer.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>All materialized rows, or an empty list when none match.</returns>
    ValueTask<IReadOnlyList<TRow>> QueryListAsync<TRow>(
        AdmittedStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken = default
    );

    /// <summary>Executes a non-query statement (insert/update/delete) and returns affected rows.</summary>
    /// <param name="statement">The statement, as admitted.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of affected rows.</returns>
    ValueTask<int> ExecuteAsync(
        AdmittedStatement statement,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Whether the statements given to <see cref="ExecuteBatchAsync"/> outside a transaction are one transaction by
    /// themselves (053). Where they are not, each commits on its own, and they are taken to run one after the other, as
    /// <see cref="StatementsInTurn"/> does: what observes them may run them so.
    /// </summary>
    bool CommitsBatchAsOne { get; }

    /// <summary>
    /// Runs statements in their order, in as few round trips as the provider can, and answers each. After the first
    /// that the database fails, none runs; after a row that C# fails to read, the others may have run. What has to hold
    /// before a statement (065, 067) has to hold for each of them before the first is run. A statement that lacks the row
    /// it has to give does not fail here: its caller looks once all have run, and nothing is begun for it (070). A provider without batches calls
    /// <see cref="StatementsInTurn.ExecuteAsync"/>.
    /// </summary>
    /// <param name="statements">The statements, which need no value from one another.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when every statement is answered.</returns>
    ValueTask ExecuteBatchAsync(
        IReadOnlyList<BatchedStatement> statements,
        CancellationToken cancellationToken = default
    );
}
