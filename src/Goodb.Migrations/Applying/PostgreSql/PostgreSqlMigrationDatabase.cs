using Goodb.Abstractions.Providers;
using Goodb.Migrations.Changes.PostgreSql;
using Goodb.Migrations.Functions;
using Goodb.Migrations.Translation;
using Goodb.Migrations.Translation.PostgreSql;
using Goodb.PostgreSql;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>PostgreSQL as a database that migrations are applied to.</summary>
internal sealed class PostgreSqlMigrationDatabase : IMigrationDatabase
{
    private PostgreSqlMigrationDatabase() { }

    public static PostgreSqlMigrationDatabase Instance { get; } = new();

    public string Name => "postgres";

    public IDatabaseTranslation Translation => PostgreSqlTranslation.Instance;

    public IChangeWriter Changes => PostgreSqlChangeWriter.Instance;

    /// <inheritdoc/>
    public string WithJoinedCoalesce(string sql) =>
        CoalesceText.Joined(sql, DatabaseName.PostgreSql);

    public IStatementExecution ExecutionOfAMigration() => new PostgreSqlStatementExecution();

    public IStatementExecution ExecutionOfAMigration(PreparedMigration migration) =>
        new PostgreSqlStatementExecution(disableRowSecurity: migration.TouchesRows);

    public async ValueTask<IRunLock> LockAsync(
        IDataSource dataSource,
        CancellationToken cancellationToken
    ) => await PostgreSqlRunLock.TakeAsync(dataSource, cancellationToken).ConfigureAwait(false);

    // An advisory lock is of one database, so this is never the one of the history.
    public ValueTask<IRunLock> HoldEmptyAsync(
        IDataSource dataSource,
        CancellationToken cancellationToken
    ) => LockAsync(dataSource, cancellationToken);

    public IHistoryRecords HistoryOf(IDbSession session, HistorySchema schema) =>
        PostgreSqlHistoryTable.Of(session, schema);

    public IScriptText ScriptText(HistorySchema schema, string? migrationsDirectory) =>
        new PostgreSqlScriptText(schema, migrationsDirectory);

    public async ValueTask<MigrationRefusal?> RefusalBeforeAsync(
        IDbSession session,
        IReadOnlyList<PreparedMigration> pending,
        CancellationToken cancellationToken
    )
    {
        if (pending.SelectMany(x => x.Statements).OfType<MakeViewSql>().Any())
        {
            var olderServer = await ViewServerCheck
                .ProblemOfAsync(session, cancellationToken)
                .ConfigureAwait(false);

            if (olderServer is not null)
            {
                return MigrationRefusal.Of(
                    DiagnosticDescriptors.ServerWithoutViews,
                    olderServer + "\nNothing was applied."
                );
            }
        }

        var needs = pending
            .SelectMany(x => x.Statements)
            .OfType<ExtensionChangeSql>()
            .Select(x => x.Need)
            .ToList();

        var roles = pending
            .SelectMany(x => x.Statements)
            .OfType<RolePolicyChangeSql>()
            .SelectMany(x => x.Roles)
            .Select(x => x.Value);

        var missingRole = await PolicyRoleCheck
            .ProblemOfAsync(session, roles, "run apply again", cancellationToken)
            .ConfigureAwait(false);

        if (missingRole is not null)
        {
            return MigrationRefusal.Of(
                DiagnosticDescriptors.UnknownPolicyRole,
                missingRole + "\nNothing was applied."
            );
        }

        var problem = await new ExtensionCheck(session, ExtensionRefusals.Again)
            .ProblemOfAsync(needs, cancellationToken)
            .ConfigureAwait(false);

        if (problem is null)
        {
            return null;
        }

        var refusal = ExtensionRefusals.Of(problem);

        return refusal with
        {
            Message = refusal.Message + "\nNothing was applied.",
        };
    }

    public IFunctionLookup FunctionsOf(IDbSession session) => new PostgreSqlFunctionLookup(session);

    public ITableLookup TablesOf(IDbSession session) => new PostgreSqlTableLookup(session);

    public IViewLookup ViewsOf(IDbSession session) => new PostgreSqlViewLookup(session);

    public IIndexLookup IndexesOf(IDbSession session) => new PostgreSqlIndexLookup(session);

    public IConstraintLookup ConstraintsOf(IDbSession session) =>
        new PostgreSqlConstraintLookup(session);

    public IDefaultLookup DefaultsOf(IDbSession session) => new PostgreSqlDefaultLookup(session);
}
