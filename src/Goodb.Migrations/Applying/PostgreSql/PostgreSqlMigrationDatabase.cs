using Goodb.Abstractions.Providers;
using Goodb.Migrations.Translation;
using Goodb.Migrations.Translation.PostgreSql;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>PostgreSQL as a database that migrations are applied to.</summary>
internal sealed class PostgreSqlMigrationDatabase : IMigrationDatabase
{
    private PostgreSqlMigrationDatabase() { }

    public static PostgreSqlMigrationDatabase Instance { get; } = new();

    public string ScriptProvider => "postgres";

    public IStatementExecution ExecutionOfAMigration() => new PostgreSqlStatementExecution();

    public IDatabaseTranslation Translation => PostgreSqlTranslation.Instance;

    public IChangeWriter Changes => PostgreSqlChangeWriter.Instance;

    public async ValueTask<IRunLock> LockAsync(
        IDataSource dataSource,
        CancellationToken cancellationToken
    ) => await PostgreSqlRunLock.TakeAsync(dataSource, cancellationToken).ConfigureAwait(false);

    public IHistoryRecords HistoryOf(IDbSession session, HistorySchema schema) =>
        PostgreSqlHistoryTable.Of(session, schema);

    public IScriptText ScriptText(HistorySchema schema) => new PostgreSqlScriptText(schema);

    public ITableLookup TablesOf(IDbSession session) => new PostgreSqlTableLookup(session);
}
