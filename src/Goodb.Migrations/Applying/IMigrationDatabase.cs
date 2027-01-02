using Goodb.Abstractions.Providers;
using Goodb.Migrations.Functions;
using Goodb.Migrations.Translation;

namespace Goodb.Migrations.Applying;

/// <summary>
/// What applying migrations asks of a kind of database. What is particular to one is behind it, in an adapter.
/// </summary>
internal interface IMigrationDatabase
{
    /// <summary>What <c>--provider</c> of <c>goodb migration script</c> calls it.</summary>
    string Name { get; }

    /// <summary>Runs the statements of one migration: it may remember what it did in it.</summary>
    IStatementExecution ExecutionOfAMigration();

    /// <summary>Runs the statements of <paramref name="migration"/>, with what the database needs for it.</summary>
    IStatementExecution ExecutionOfAMigration(PreparedMigration migration) =>
        ExecutionOfAMigration();

    /// <summary>What it decides of the translation of migrations.</summary>
    IDatabaseTranslation Translation { get; }

    /// <summary>Writes the changes of a translation as the statements of such a database.</summary>
    IChangeWriter Changes { get; }

    /// <summary>Waits for the lock of the database, on a session of its own.</summary>
    ValueTask<IRunLock> LockAsync(IDataSource dataSource, CancellationToken cancellationToken);

    /// <summary>
    /// Opens a database that nobody else has, as a run holds one. It does not wait for the lock of the history, which the
    /// run that asks may hold.
    /// </summary>
    ValueTask<IRunLock> HoldEmptyAsync(IDataSource dataSource, CancellationToken cancellationToken);

    /// <summary>
    /// The SQL of a record without what a run wrote into it of the rows that were there, which no file says.
    /// </summary>
    string WithoutWhatRowsSay(string sql) => sql;

    /// <summary>
    /// The SQL of a record with one <c>COALESCE</c> for a chain of <c>??</c>, whichever version of Goodb wrote it,
    /// and with a literal converted once: the form in which two records are compared.
    /// </summary>
    string WithJoinedCoalesce(string sql);

    /// <exception cref="InvalidOperationException">The session is not of this kind of database.</exception>
    IHistoryRecords HistoryOf(IDbSession session, HistorySchema schema);

    IScriptText ScriptText(HistorySchema schema, string? migrationsDirectory);

    /// <summary>
    /// Why the database cannot be given what the pending migrations ask of it, found before the first of them runs, or
    /// null.
    /// </summary>
    ValueTask<MigrationRefusal?> RefusalBeforeAsync(
        IDbSession session,
        IReadOnlyList<PreparedMigration> pending,
        CancellationToken cancellationToken
    );

    /// <summary>Asks a database for functions through a session of this kind.</summary>
    IFunctionLookup FunctionsOf(IDbSession session);

    /// <summary>Looks at the tables of a database through a session of this kind.</summary>
    ITableLookup TablesOf(IDbSession session);

    /// <summary>Looks at the views of a database through a session of this kind.</summary>
    IViewLookup ViewsOf(IDbSession session);

    /// <summary>Looks at the indexes of a database through a session of this kind.</summary>
    IIndexLookup IndexesOf(IDbSession session);

    /// <summary>Looks at the constraints and foreign keys of a database through a session of this kind.</summary>
    IConstraintLookup ConstraintsOf(IDbSession session);

    /// <summary>Looks at the defaults of the columns of a database through a session of this kind.</summary>
    IDefaultLookup DefaultsOf(IDbSession session);
}
