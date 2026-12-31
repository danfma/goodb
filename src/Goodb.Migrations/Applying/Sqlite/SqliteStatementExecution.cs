using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.Applying.Sqlite;

/// <inheritdoc cref="IStatementExecution"/>
/// <remarks>
/// One for each migration. A migration in a transaction runs with foreign keys off, since a drop of a table with them on
/// deletes the rows that refer to it with <c>ON DELETE CASCADE</c>, and they cannot be turned off inside a transaction.
/// What they would have refused is checked before the commit.
/// </remarks>
internal sealed class SqliteStatementExecution : IStatementExecution
{
    private const string ForeignKeysOn = "PRAGMA foreign_keys = ON";

    private readonly HashSet<string> _rebuilt = new(SqliteNameComparer.Instance);

    private IReadOnlyList<SqliteOrphan> _orphans = [];

    public async ValueTask BeforeTransactionAsync(
        IDbSession session,
        CancellationToken cancellationToken
    ) =>
        await new SqliteCatalog(session)
            .ExecuteAsync("PRAGMA foreign_keys = OFF", cancellationToken)
            .ConfigureAwait(false);

    public async ValueTask PrepareSessionAsync(
        IDbSession session,
        bool forTransactionOnly,
        CancellationToken cancellationToken
    )
    {
        var catalog = new SqliteCatalog(session);
        await GuardAsync(catalog, cancellationToken).ConfigureAwait(false);

        if (forTransactionOnly)
        {
            _orphans = await OrphansBeforeAsync(catalog, cancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask<Execution> ExecuteAsync(
        IDbSession session,
        ChangeSql statement,
        CancellationToken cancellationToken
    )
    {
        var catalog = new SqliteCatalog(session);

        // A block before this statement may have set them.
        if (statement is not { IsAsWritten: true })
        {
            await GuardAsync(catalog, cancellationToken).ConfigureAwait(false);
        }

        switch (statement)
        {
            case SqliteAlterationStatement alteration:
                var rewritten = await AlterAsync(catalog, alteration.Alteration, cancellationToken)
                    .ConfigureAwait(false);

                return new Execution(rewritten);

            case DataSql:
                var rows = await catalog
                    .WriteAsync(statement.Sql, cancellationToken)
                    .ConfigureAwait(false);

                return new Execution(Rows: rows);

            case SqliteDropTableStatement drop:
                await RefuseALossAsync(catalog, drop, cancellationToken).ConfigureAwait(false);
                break;

            case SqliteDropViewStatement drop:
                await SqliteTableGuard
                    .RefuseReadersAsync(catalog, drop.View, cancellationToken)
                    .ConfigureAwait(false);

                break;
        }

        try
        {
            await RunAsync(catalog, statement, cancellationToken).ConfigureAwait(false);
        }
        catch (DbException failure)
            when (statement.Refusal is { } refusing && SqliteRefusals.IsOfRows(failure))
        {
            throw new StatementRefusedException(
                DiagnosticDescriptors.ExistingRowsRefuse,
                $"{refusing.Problem} {refusing.Query}",
                [refusing.Query]
            );
        }

        return new Execution();
    }

    public ValueTask BeforeCommitAsync(IDbSession session, CancellationToken cancellationToken) =>
        SqliteForeignKeyCheck.RefuseAsync(
            new SqliteCatalog(session),
            _orphans,
            _rebuilt,
            cancellationToken
        );

    public async ValueTask AfterTransactionAsync(IDbSession session) =>
        await new SqliteCatalog(session)
            .ExecuteAsync(ForeignKeysOn, CancellationToken.None)
            .ConfigureAwait(false);

    // The file is here: a commit that fails has not been made.
    public bool IsUnanswered(DbException failure) => false;

    // SQLite has one code for every mistake of a statement.
    public bool IsNameTaken(DbException failure) =>
        failure.Message.Contains("already exists", StringComparison.Ordinal);

    public string? MissingValueNote(ChangeSql statement) => null;

    private async ValueTask<string> AlterAsync(
        SqliteCatalog catalog,
        SqliteAlteration alteration,
        CancellationToken cancellationToken
    )
    {
        await RefuseForeignKeysOnAsync(catalog, cancellationToken).ConfigureAwait(false);

        var alterer = new SqliteTableAlterer(catalog, alteration);
        var ran = await alterer.RunAsync(cancellationToken).ConfigureAwait(false);

        if (alterer.IsRebuilt)
        {
            _rebuilt.Add(alteration.Table);
        }

        return ran;
    }

    // A query of a block may be there to fail on a row that must not be.
    private static ValueTask RunAsync(
        SqliteCatalog catalog,
        ChangeSql statement,
        CancellationToken cancellationToken
    ) =>
        statement.IsAsWritten
            ? catalog.RunToEndAsync(statement.Sql, cancellationToken)
            : catalog.ExecuteAsync(statement.Sql, cancellationToken);

    private static async ValueTask RefuseALossAsync(
        SqliteCatalog catalog,
        SqliteDropTableStatement statement,
        CancellationToken cancellationToken
    )
    {
        await RefuseForeignKeysOnAsync(catalog, cancellationToken).ConfigureAwait(false);

        var table = SqliteRenderer.TableName(statement.Drop.Table.Table);
        var columns = await catalog.ColumnsAsync(table, cancellationToken).ConfigureAwait(false);
        SqliteTableGuard.RefuseUnknownColumns(table, columns, statement.Drop.Table);

        await SqliteTableGuard
            .RefuseDependentsAsync(catalog, table, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async ValueTask GuardAsync(
        SqliteCatalog catalog,
        CancellationToken cancellationToken
    )
    {
        foreach (var setting in SqliteSessionReset.Guarded)
        {
            await catalog.ExecuteAsync(setting, cancellationToken).ConfigureAwait(false);
        }
    }

    // With them on, the drop of a table deletes rows of others. Nothing here turns them on; this says so, if a
    // statement ever did.
    private static async ValueTask RefuseForeignKeysOnAsync(
        SqliteCatalog catalog,
        CancellationToken cancellationToken
    )
    {
        var isOn = await catalog
            .NumberAsync("PRAGMA foreign_keys", cancellationToken)
            .ConfigureAwait(false);

        if (isOn != 0)
        {
            throw new InvalidOperationException(
                "A table is not rebuilt or dropped while foreign keys are enforced."
            );
        }
    }

    // A database whose keys cannot be checked at all has no rows that are known to lack a parent: the check before
    // the commit then fails.
    private static async ValueTask<IReadOnlyList<SqliteOrphan>> OrphansBeforeAsync(
        SqliteCatalog catalog,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await SqliteForeignKeyCheck
                .OrphansAsync(catalog, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (DbException)
        {
            return [];
        }
    }
}
