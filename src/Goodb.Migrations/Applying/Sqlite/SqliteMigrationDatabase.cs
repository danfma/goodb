using Goodb.Abstractions.Providers;
using Goodb.Migrations.Functions;
using Goodb.Migrations.Translation;
using Goodb.Migrations.Translation.Sqlite;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>SQLite as a database that migrations are applied to.</summary>
internal sealed class SqliteMigrationDatabase : IMigrationDatabase
{
    private SqliteMigrationDatabase() { }

    public static SqliteMigrationDatabase Instance { get; } = new();

    public string Name => "sqlite";

    // A new one: it remembers what the migration rebuilt.
    public IStatementExecution ExecutionOfAMigration() => new SqliteStatementExecution();

    public IDatabaseTranslation Translation => SqliteTranslation.Instance;

    public IChangeWriter Changes => SqliteChangeWriter.Instance;

    public async ValueTask<IRunLock> LockAsync(
        IDataSource dataSource,
        CancellationToken cancellationToken
    ) => await SqliteRunLock.TakeAsync(dataSource, cancellationToken).ConfigureAwait(false);

    public async ValueTask<IRunLock> HoldEmptyAsync(
        IDataSource dataSource,
        CancellationToken cancellationToken
    ) => await SqliteRunLock.OfEmptyAsync(dataSource, cancellationToken).ConfigureAwait(false);

    public string WithoutWhatRowsSay(string sql) => SqliteRebuild.WithoutKeptNumbers(sql);

    /// <inheritdoc/>
    public string WithJoinedCoalesce(string sql) => CoalesceText.Joined(sql, DatabaseName.Sqlite);

    public IHistoryRecords HistoryOf(IDbSession session, HistorySchema schema) =>
        SqliteHistoryTable.Of(session, schema);

    public IScriptText ScriptText(HistorySchema schema, string? migrationsDirectory) =>
        new SqliteScriptText(schema);

    public ITableLookup TablesOf(IDbSession session) => new SqliteTableLookup(session);

    public IViewLookup ViewsOf(IDbSession session) => new SqliteViewLookup(session);

    public IIndexLookup IndexesOf(IDbSession session) => new SqliteIndexLookup(session);

    public IConstraintLookup ConstraintsOf(IDbSession session) =>
        new SqliteConstraintLookup(session);

    public IDefaultLookup DefaultsOf(IDbSession session) => new SqliteDefaultLookup(session);

    // It has no extensions, which the translation passes over.
    public ValueTask<MigrationRefusal?> RefusalBeforeAsync(
        IDbSession session,
        IReadOnlyList<PreparedMigration> pending,
        CancellationToken cancellationToken
    ) => ValueTask.FromResult<MigrationRefusal?>(null);

    public IFunctionLookup FunctionsOf(IDbSession session) => SqliteFunctionLookup.Instance;
}
