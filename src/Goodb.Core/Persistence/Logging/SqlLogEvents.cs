namespace Goodb.Core.Persistence.Logging;

/// <summary>
/// The category and the events of the log of the SQL, for an application to filter by. The numbers and the names do not
/// change.
/// </summary>
public static class SqlLogEvents
{
    /// <summary>The category of every entry.</summary>
    public const string Category = "Goodb.Sql";

    /// <summary>A statement ran to its end.</summary>
    public const int StatementExecuted = 1001;

    /// <summary>The name of <see cref="StatementExecuted"/>.</summary>
    public const string StatementExecutedName = nameof(StatementExecuted);

    /// <summary>The rows of a statement were not read to the end.</summary>
    public const int StatementStopped = 1002;

    /// <summary>The name of <see cref="StatementStopped"/>.</summary>
    public const string StatementStoppedName = nameof(StatementStopped);

    /// <summary>A statement failed.</summary>
    public const int StatementFailed = 1003;

    /// <summary>The name of <see cref="StatementFailed"/>.</summary>
    public const string StatementFailedName = nameof(StatementFailed);

    /// <summary>The caller cancelled a statement.</summary>
    public const int StatementCancelled = 1004;

    /// <summary>The name of <see cref="StatementCancelled"/>.</summary>
    public const string StatementCancelledName = nameof(StatementCancelled);

    /// <summary>A transaction began.</summary>
    public const int TransactionBegun = 1011;

    /// <summary>The name of <see cref="TransactionBegun"/>.</summary>
    public const string TransactionBegunName = nameof(TransactionBegun);

    /// <summary>A commit ended.</summary>
    public const int TransactionCommitted = 1012;

    /// <summary>The name of <see cref="TransactionCommitted"/>.</summary>
    public const string TransactionCommittedName = nameof(TransactionCommitted);

    /// <summary>A rollback ended.</summary>
    public const int TransactionRolledBack = 1013;

    /// <summary>The name of <see cref="TransactionRolledBack"/>.</summary>
    public const string TransactionRolledBackName = nameof(TransactionRolledBack);

    /// <summary>The wait for the schema lock ended.</summary>
    public const int SchemaLocked = 1014;

    /// <summary>The name of <see cref="SchemaLocked"/>.</summary>
    public const string SchemaLockedName = nameof(SchemaLocked);

    /// <summary>A begin, commit, rollback or wait for the schema lock failed.</summary>
    public const int TransactionFailed = 1015;

    /// <summary>The name of <see cref="TransactionFailed"/>.</summary>
    public const string TransactionFailedName = nameof(TransactionFailed);

    /// <summary>The caller cancelled a begin, commit, rollback or wait for the schema lock.</summary>
    public const int TransactionCancelled = 1016;

    /// <summary>The name of <see cref="TransactionCancelled"/>.</summary>
    public const string TransactionCancelledName = nameof(TransactionCancelled);

    /// <summary>A savepoint was set in a transaction of the application (051).</summary>
    public const int SavepointSet = 1017;

    /// <summary>The name of <see cref="SavepointSet"/>.</summary>
    public const string SavepointSetName = nameof(SavepointSet);

    /// <summary>A savepoint was released: its work is kept or dropped with the transaction of the application.</summary>
    public const int SavepointReleased = 1018;

    /// <summary>The name of <see cref="SavepointReleased"/>.</summary>
    public const string SavepointReleasedName = nameof(SavepointReleased);

    /// <summary>The work since a savepoint was undone.</summary>
    public const int SavepointRolledBack = 1019;

    /// <summary>The name of <see cref="SavepointRolledBack"/>.</summary>
    public const string SavepointRolledBackName = nameof(SavepointRolledBack);

    /// <summary>The connection of a session could not be opened, or the function of the application that configures it failed.</summary>
    public const int ConnectionFailed = 1021;

    /// <summary>The name of <see cref="ConnectionFailed"/>.</summary>
    public const string ConnectionFailedName = nameof(ConnectionFailed);

    /// <summary>The caller cancelled the opening of a connection.</summary>
    public const int ConnectionCancelled = 1022;

    /// <summary>The name of <see cref="ConnectionCancelled"/>.</summary>
    public const string ConnectionCancelledName = nameof(ConnectionCancelled);
}
