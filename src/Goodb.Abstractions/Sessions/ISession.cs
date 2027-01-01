using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;

namespace Goodb.Abstractions.Sessions;

/// <summary>
/// A connection scope and an executor for authored GoodbQL queries and commands. It is stateless: it does
/// **not** cache entities, track changes, hold snapshots, or auto-persist a mutable graph — every read goes to
/// the database and writes are explicit authored commands (FR-002/FR-003). Generated query/command methods are
/// C# 14 extension members on this interface.
/// </summary>
/// <remarks>
/// Outside a transaction each unit commits on its own as soon as it completes. To group several units, call
/// <see cref="BeginTransactionAsync(CancellationToken)"/>: every call on the session then runs inside that transaction until it
/// is committed, rolled back or disposed. A session has at most one active transaction; open another session
/// for an independent one.
/// <para>
/// A session runs one call at a time: finish a call, an <c>await foreach</c> included, before the next one, and
/// open another session for work that runs at the same time. A provider may refuse a second call. The exception is
/// a rollback, which gives up a commit that waits, where the provider takes it (see
/// <see cref="ISessionTransaction.RollbackAsync"/>).
/// </para>
/// <para>
/// A session can be disposed while a call of it has not ended, as when a caller stops waiting for it. It takes no
/// further statement, and the call may go on: its connection is closed no later than when it ends. Whether a commit
/// that waits goes on or is given up depends on the provider; its result says which.
/// </para>
/// <para>
/// A session that a provider creates over a connection of the application leaves it open. Created with its transaction,
/// it has no transaction of its own to begin, and <see cref="JoinOrBeginTransactionAsync"/> sets a savepoint. The one case in
/// which the transaction, and on PostgreSQL the connection, does not stay as it is: a savepoint that cannot be rolled back
/// ends the whole transaction with nothing saved. The disposal of the session throws
/// <see cref="InvalidOperationException"/> when it is what finds this out.
/// </para>
/// </remarks>
public interface ISession : IAsyncDisposable
{
    /// <summary>The dialect this session executes against — generated unit methods select their SQL variant by this (005 FR-003).</summary>
    DialectId Dialect { get; }

    /// <summary>Executes a build-time-compiled query and streams its statically-known result type.</summary>
    /// <typeparam name="TResult">The result type (full entity or projection).</typeparam>
    /// <param name="query">The compiled query.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>An async stream of immutable results.</returns>
    /// <exception cref="InvalidOperationException">
    /// The transaction ended while its rows were read, where the database cannot go on with them, as PostgreSQL.
    /// </exception>
    IAsyncEnumerable<TResult> QueryAsync<TResult>(
        CompiledQuery<TResult> query,
        CancellationToken cancellationToken = default
    );

    /// <summary>Executes a build-time-compiled query and reads all of its rows into a list.</summary>
    /// <typeparam name="TResult">The result type (full entity or projection).</typeparam>
    /// <param name="query">The compiled query.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>All immutable results, or an empty list when none match.</returns>
    ValueTask<IReadOnlyList<TResult>> QueryListAsync<TResult>(
        CompiledQuery<TResult> query,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Executes a statement that gives one result at most, as a <c>select one</c> or a <c>returning one</c>, which the
    /// build proves. Of several rows it reads the first and stops.
    /// </summary>
    /// <typeparam name="TResult">The result type.</typeparam>
    /// <param name="query">The compiled query.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The single result, or <see langword="null"/> when none match.</returns>
    ValueTask<TResult?> QuerySingleOrDefaultAsync<TResult>(
        CompiledQuery<TResult> query,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Executes a build-time-compiled write command (authored DQL <c>insert</c>/<c>update</c>/<c>delete</c>)
    /// (inside the active transaction, if any) and returns its single result (FR-002/FR-005). Generated command
    /// methods on <c>{Module}Commands</c> call this.
    /// </summary>
    /// <typeparam name="TResult">The statically-known result type.</typeparam>
    /// <param name="command">The compiled command.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The command's result (e.g. the inserted row via <c>RETURNING</c>).</returns>
    ValueTask<TResult> ExecuteCommandAsync<TResult>(
        CompiledCommand<TResult> command,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Executes a write command that returns an affected-row count (authored <c>update</c>/<c>delete</c>)
    /// inside the active transaction, if any (FR-002/FR-011). A zero count on a concurrency-token-matched command
    /// signals a conflict to the caller.
    /// </summary>
    /// <param name="statement">The prebuilt, parameter-bound statement.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of affected rows.</returns>
    ValueTask<int> ExecuteWriteAsync(
        SqlStatement statement,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Runs the statements of a batch, in the active transaction if any. It begins nothing (070): generated units use it
    /// for the statements of a mutation that need nothing from the database between them (053), and open what a block
    /// <c>atomic</c> says around it.
    /// </summary>
    /// <remarks>
    /// Without a transaction, and in one of the application (051), what the statements wrote before one of them failed may
    /// stay: a provider without batches runs them one after the other, and one that sends them as one, as PostgreSQL,
    /// promises nothing of it. A statement that lacks the row it has to give, as an <c>insert</c> that a trigger or a rule
    /// suppresses, and a row that C# fails to read make this call throw. To have the statements all or nothing, run the
    /// batch in a transaction, which cannot be committed after any of that. There, the statements after a missing row may
    /// have run too: when one of them fails, its exception is thrown and not the one of the missing row. A statement that
    /// has to stop those after it when it matches nothing has to be the last of its batch.
    /// <para>
    /// The policies of the tables hold each statement as if it were alone (041, 065), and session values that the
    /// application applies (067) are compared once: when one statement is refused so, none is run. A refusal of the
    /// provider or of the database, as of the role (065) or of the values that the application applies (067), counts as
    /// sent; what the session refuses itself, as a policy that its values do not hold or a lock outside a transaction,
    /// leaves the batch to run.
    /// </para>
    /// </remarks>
    /// <param name="batch">The statements. What <c>AddRow</c> and <c>AddCount</c> returned gives each result.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when every statement ran.</returns>
    /// <exception cref="InvalidOperationException">
    /// A statement gave no row where it has to; a policy or the session values refuse a statement, and none was run; or
    /// the batch has already been sent, whatever its answer was.
    /// </exception>
    ValueTask ExecuteBatchAsync(
        StatementBatch batch,
        CancellationToken cancellationToken = default
    );

    /// <summary>Begins an explicit transaction that every following call on this session runs inside.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The transaction; dispose it without committing to roll it back.</returns>
    /// <exception cref="InvalidOperationException">
    /// The session already has an active transaction, or was created with a transaction of the application.
    /// </exception>
    ValueTask<ISessionTransaction> BeginTransactionAsync(
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Begins an explicit transaction with an isolation level, for reading alone, or both, that every following call on
    /// this session runs inside.
    /// </summary>
    /// <param name="options">What the transaction is asked for.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The transaction; dispose it without committing to roll it back.</returns>
    /// <exception cref="InvalidOperationException">
    /// The session already has an active transaction, or was created with a transaction of the application, which chose
    /// these itself.
    /// </exception>
    ValueTask<ISessionTransaction> BeginTransactionAsync(
        SessionTransactionOptions options,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Joins the active transaction, or begins one when there is none, so that several calls succeed or fail
    /// together wherever they run. A generated block <c>atomic</c> uses it.
    /// </summary>
    /// <remarks>
    /// Committing a joined transaction only reports that this part is done; the outer transaction decides.
    /// Leaving it without committing makes the outer transaction impossible to commit.
    /// </remarks>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A transaction to commit once all the calls succeeded.</returns>
    ValueTask<ISessionTransaction> JoinOrBeginTransactionAsync(
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Sets a savepoint in the active transaction, one of the application included (051), so that what follows can be
    /// undone alone: a failure before its commit rolls back to it, and the transaction goes on and can still be
    /// committed. A generated block <c>atomic(mode: "checkpoint")</c> uses it.
    /// </summary>
    /// <remarks>
    /// Committing releases the savepoint, and disposing without a commit rolls back to it. A savepoint that cannot be
    /// rolled back to leaves the transaction impossible to commit, and ends one of the application with nothing saved.
    /// End the checkpoint before the transaction: a commit of the transaction keeps what an open one holds.
    /// </remarks>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The savepoint, to commit once all the calls succeeded.</returns>
    /// <exception cref="InvalidOperationException">The session has no transaction: none is opened here.</exception>
    ValueTask<ISessionTransaction> BeginCheckpointAsync(
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Refuses, before anything is sent, a unit with a block <c>atomic(mode: "checkpoint")</c> where the session has no
    /// transaction. Generated units use it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The session has no transaction.</exception>
    void RequireTransactionForCheckpoint();

    /// <summary>
    /// Refuses, before anything is sent, a mutation that calls a function whose lock the database holds until the
    /// transaction ends, where the session has none (110). Generated units use it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The session has no transaction.</exception>
    void RequireTransactionForLock();

    /// <summary>
    /// Forbids the commit of the active transaction, for a unit that fails in C# after a statement of it ran (070): what
    /// that statement wrote is part of a mutation that throws. Generated units use it.
    /// </summary>
    /// <remarks>
    /// The commit then throws, as after a call that the database failed; a savepoint of
    /// <see cref="BeginCheckpointAsync"/> that is rolled back allows it again. Without a transaction that the session
    /// began it does nothing: the commit of one of the application (051) is not the session's to forbid.
    /// </remarks>
    void ForbidCommit();

    /// <summary>The values of one module that the session was opened with (041). Generated units use it.</summary>
    /// <typeparam name="TValues">The generated record of the module.</typeparam>
    /// <returns>The values.</returns>
    /// <exception cref="InvalidOperationException">The session was opened without them.</exception>
    TValues SessionValues<TValues>()
        where TValues : class, ISessionValues;

    /// <summary>
    /// Refuses, before anything is sent, a unit whose tables have policies that the session cannot hold (041).
    /// Generated units use it. A table that a role of its own may reach without the values (065) passes here: only the
    /// database knows the role, so each statement over it is refused there instead, for any other role.
    /// </summary>
    /// <param name="tables">The policed tables of the unit.</param>
    /// <exception cref="InvalidOperationException">
    /// The session was opened without the values that a policy reads, and no role goes without them.
    /// </exception>
    void RequirePolicies(IReadOnlyList<PolicedTable> tables);
}
