using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>
/// Compares the predicate of an existing partial index with what PostgreSQL produces for the declared one over a
/// temporary copy of the table inside a rolled-back transaction.
/// </summary>
internal sealed class PostgreSqlIndexCondition(IDbSession session)
{
    private const string TempPrivilegeCheck =
        "SELECT pg_catalog.has_database_privilege(pg_catalog.current_database(), 'TEMP') "
        + "AND pg_catalog.current_setting('transaction_read_only') <> 'on'";

    private const string ShortLockTimeout = "SET LOCAL lock_timeout = '1s'";

    private const string ProbePredicate =
        "SELECT coalesce(pg_catalog.pg_get_expr(i.indpred, i.indrelid), '') "
        + "FROM pg_catalog.pg_index i "
        + "JOIN pg_catalog.pg_class c ON c.oid = i.indexrelid "
        + "JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace "
        + "WHERE n.oid = pg_catalog.pg_my_temp_schema() AND c.relname = $1::name";

    private const string NoTempReason = "the role cannot create a temporary table.";

    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    private bool? _canCreateTempTable;

    public async ValueTask<IndexConditionComparison?> CompareAsync(
        IndexDef index,
        string actualCondition,
        string quotedTable,
        CancellationToken cancellationToken
    )
    {
        if (!await CanCreateTempTableAsync(cancellationToken).ConfigureAwait(false))
        {
            return new IndexConditionComparison.NotCompared(NoTempReason);
        }

        try
        {
            await session.BeginAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbException failure)
        {
            return new IndexConditionComparison.NotCompared(failure.Message);
        }

        try
        {
            return await ProbeInTransactionAsync(
                    index,
                    actualCondition,
                    quotedTable,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
        catch (DbException failure)
        {
            if (failure.SqlState == "25006")
            {
                _canCreateTempTable = false;

                return new IndexConditionComparison.NotCompared(NoTempReason);
            }

            return new IndexConditionComparison.NotCompared(failure.Message);
        }
        finally
        {
            await session.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async ValueTask<IndexConditionComparison?> ProbeInTransactionAsync(
        IndexDef index,
        string actualCondition,
        string quotedTable,
        CancellationToken cancellationToken
    )
    {
        var suffix = Guid.NewGuid().ToString("N")[..16];
        var probeTable = new TableRef("pg_temp", $"goodb_p_{suffix}");
        var probeIndexName = $"goodb_i_{suffix}";
        var probeIndex = index with { Name = probeIndexName, IsUnique = false, Include = new([]) };

        // Avoid blocking status behind a concurrent apply holding an exclusive lock on the table.
        await ExecuteAsync(ShortLockTimeout, cancellationToken).ConfigureAwait(false);

        await ExecuteAsync(
                $"CREATE TEMP TABLE {Renderer.Quote(probeTable.Name)} (LIKE {quotedTable}) ON COMMIT DROP",
                cancellationToken
            )
            .ConfigureAwait(false);

        var createIndex = Renderer.Render(
            new CreateIndexStatement(probeTable, probeIndex, IfNotExists: false)
        );

        await ExecuteAsync(createIndex, cancellationToken).ConfigureAwait(false);

        var declaredCondition = await ReadProbePredicateAsync(probeIndexName, cancellationToken)
            .ConfigureAwait(false);

        return string.Equals(actualCondition, declaredCondition, StringComparison.Ordinal)
            ? null
            : new IndexConditionComparison.Differs(actualCondition, declaredCondition);
    }

    private ValueTask<int> ExecuteAsync(string sql, CancellationToken cancellationToken) =>
        session.ExecuteAsync(new AdmittedStatement(new PreparedStatement(sql)), cancellationToken);

    private async ValueTask<bool> CanCreateTempTableAsync(CancellationToken cancellationToken)
    {
        if (_canCreateTempTable is { } cached)
        {
            return cached;
        }

        var answer = session.QueryAsync(
            new AdmittedStatement(new PreparedStatement(TempPrivilegeCheck)),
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

    private async ValueTask<string> ReadProbePredicateAsync(
        string probeIndexName,
        CancellationToken cancellationToken
    )
    {
        var statement = new PreparedStatement(
            ProbePredicate,
            writer => writer.Write(1, probeIndexName)
        );

        var answer = session.QueryAsync(
            new AdmittedStatement(statement),
            static x => x.GetValue<string>(0),
            cancellationToken
        );

        var predicate = string.Empty;

        await foreach (var row in answer.ConfigureAwait(false))
        {
            predicate = row;
        }

        return predicate;
    }
}
