using Goodb.Abstractions.Providers;
using Goodb.Migrations.Translation;

namespace Goodb.Migrations.Applying;

/// <summary>
/// What applying migrations asks of a kind of database. What is particular to one is behind it, in an adapter.
/// </summary>
internal interface IMigrationDatabase
{
    IStatementExecution Statements { get; }

    /// <summary>What it decides of the translation of migrations.</summary>
    IDatabaseTranslation Translation { get; }

    /// <summary>Writes the changes of a translation as the statements of such a database.</summary>
    IChangeWriter Changes { get; }

    /// <summary>Waits for the lock of the database, on a session of its own.</summary>
    ValueTask<IRunLock> LockAsync(IDataSource dataSource, CancellationToken cancellationToken);

    /// <exception cref="InvalidOperationException">The session is not of this kind of database.</exception>
    IHistoryRecords HistoryOf(IDbSession session, HistorySchema schema);

    IScriptText ScriptText(HistorySchema schema);

    /// <exception cref="InvalidOperationException">The session is not of this kind of database.</exception>
    ITableLookup TablesOf(IDbSession session);
}
