using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using SqlStatement = Goodb.Abstractions.Querying.SqlStatement;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>What was read over a temporary copy of a table, or why nothing was.</summary>
internal readonly record struct ProbeAnswer<T>(T? Read, string? Unread)
    where T : class;

/// <summary>
/// Gives a temporary copy of a table, without its rows, to who asks PostgreSQL what it makes of SQL over it. The
/// transaction is rolled back, so that nothing of it stays.
/// </summary>
internal sealed class PostgreSqlTableProbe(IDbSession session)
{
    private const string TempPrivilegeCheck =
        "SELECT pg_catalog.has_database_privilege(pg_catalog.current_database(), 'TEMP') "
        + "AND pg_catalog.current_setting('transaction_read_only') <> 'on'";

    private const string ShortLockTimeout = "SET LOCAL lock_timeout = '1s'";

    private const string NoTempReason = "the role cannot create a temporary table.";

    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    private bool? _canCreateTempTable;

    public async ValueTask<ProbeAnswer<T>> ReadAsync<T>(
        string quotedTable,
        Func<TableRef, CancellationToken, ValueTask<T>> read,
        CancellationToken cancellationToken
    )
        where T : class
    {
        if (!await CanCreateTempTableAsync(cancellationToken).ConfigureAwait(false))
        {
            return new ProbeAnswer<T>(null, NoTempReason);
        }

        try
        {
            await session.BeginAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbException failure)
        {
            return new ProbeAnswer<T>(null, failure.Message);
        }

        try
        {
            var copy = await CopyAsync(quotedTable, cancellationToken).ConfigureAwait(false);

            return new ProbeAnswer<T>(
                await read(copy, cancellationToken).ConfigureAwait(false),
                null
            );
        }
        catch (DbException failure)
        {
            if (failure.SqlState == "25006")
            {
                _canCreateTempTable = false;

                return new ProbeAnswer<T>(null, NoTempReason);
            }

            return new ProbeAnswer<T>(null, failure.Message);
        }
        finally
        {
            await session.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    public ValueTask<int> ExecuteAsync(string sql, CancellationToken cancellationToken) =>
        session.ExecuteAsync(new AdmittedStatement(new SqlStatement(sql)), cancellationToken);

    /// <summary>The first row of a query about a relation of the copy, or null.</summary>
    public async ValueTask<T?> FirstAsync<T>(
        string sql,
        string relation,
        RowMaterializer<T> read,
        CancellationToken cancellationToken
    )
        where T : class
    {
        var statement = new SqlStatement(sql, writer => writer.Write(1, relation));
        var answer = session.QueryAsync(new AdmittedStatement(statement), read, cancellationToken);
        var first = default(T);

        await foreach (var row in answer.ConfigureAwait(false))
        {
            first ??= row;
        }

        return first;
    }

    private async ValueTask<TableRef> CopyAsync(
        string quotedTable,
        CancellationToken cancellationToken
    )
    {
        var copy = new TableRef("pg_temp", $"goodb_p_{Guid.NewGuid().ToString("N")[..16]}");

        // Avoid blocking status behind a concurrent apply holding an exclusive lock on the table. It holds for apply too: a
        // table that stays locked longer leaves the index not compared.
        await ExecuteAsync(ShortLockTimeout, cancellationToken).ConfigureAwait(false);

        await ExecuteAsync(
                $"CREATE TEMP TABLE {Renderer.Quote(copy.Name)} (LIKE {quotedTable}) ON COMMIT DROP",
                cancellationToken
            )
            .ConfigureAwait(false);

        return copy;
    }

    private async ValueTask<bool> CanCreateTempTableAsync(CancellationToken cancellationToken)
    {
        if (_canCreateTempTable is { } cached)
        {
            return cached;
        }

        var answer = session.QueryAsync(
            new AdmittedStatement(new SqlStatement(TempPrivilegeCheck)),
            static x => x.GetValue<bool>(0),
            cancellationToken
        );

        var allowed = false;

        await foreach (var row in answer.ConfigureAwait(false))
        {
            allowed = row;
        }

        _canCreateTempTable = allowed;

        return allowed;
    }
}
