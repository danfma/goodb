using Goodb.Abstractions.Providers;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>PostgreSQL as a database that migrations are applied to.</summary>
internal sealed class PostgreSqlMigrationDatabase : IMigrationDatabase
{
    private PostgreSqlMigrationDatabase() { }

    public static PostgreSqlMigrationDatabase Instance { get; } = new();

    public IStatementExecution Statements { get; } = new PostgreSqlStatementExecution();

    public IChangeWriter Changes => PostgreSqlChangeWriter.Instance;

    public async ValueTask<IRunLock> LockAsync(
        IDataSource dataSource,
        CancellationToken cancellationToken
    ) => await PostgreSqlRunLock.TakeAsync(dataSource, cancellationToken).ConfigureAwait(false);

    public IHistoryRecords HistoryOf(IDbSession session, HistorySchema schema) =>
        PostgreSqlHistoryTable.Of(session, schema);

    public IScriptText ScriptText(HistorySchema schema) => new PostgreSqlScriptText(schema);
}
