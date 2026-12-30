using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using SqlStatement = Goodb.Abstractions.Querying.SqlStatement;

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
        CheckCondition condition,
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
                    condition,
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
        CheckCondition condition,
        string actualCondition,
        string quotedTable,
        CancellationToken cancellationToken
    )
    {
        var probeTable = new TableRef("pg_temp", $"goodb_p_{Guid.NewGuid().ToString("N")[..16]}");

        // Avoid blocking status behind a concurrent apply holding an exclusive lock on the table. It holds for apply too: a
        // table that stays locked longer leaves the condition not compared.
        await ExecuteAsync(ShortLockTimeout, cancellationToken).ConfigureAwait(false);

        await ExecuteAsync(
                $"CREATE TEMP TABLE {Renderer.Quote(probeTable.Name)} (LIKE {quotedTable}) ON COMMIT DROP",
                cancellationToken
            )
            .ConfigureAwait(false);

        // The condition alone: an index with the columns and the method of the declared one may not be made, as an operator
        // class of the database is none of the schema.
        var declaredCondition = await PredicateOfAsync(
                probeTable,
                Renderer.IndexCondition(condition),
                cancellationToken
            )
            .ConfigureAwait(false);

        var isSame =
            string.Equals(actualCondition, declaredCondition, StringComparison.Ordinal)
            || await IsSamePredicateOfAsync(
                    probeTable,
                    actualCondition,
                    declaredCondition,
                    cancellationToken
                )
                .ConfigureAwait(false);

        return isSame
            ? null
            : new IndexConditionComparison.Differs(actualCondition, declaredCondition);
    }

    // What PostgreSQL writes of a condition is not always what it writes once it has read that text again, as after the
    // dump of a database is restored: an 'IN' over a 'varchar' column is one. So both are read once more. One that
    // fails leaves the condition not compared.
    private async ValueTask<bool> IsSamePredicateOfAsync(
        TableRef probeTable,
        string actualCondition,
        string declaredCondition,
        CancellationToken cancellationToken
    )
    {
        var actual = await PredicateOfAsync(probeTable, actualCondition, cancellationToken)
            .ConfigureAwait(false);

        var declared = await PredicateOfAsync(probeTable, declaredCondition, cancellationToken)
            .ConfigureAwait(false);

        return string.Equals(actual, declared, StringComparison.Ordinal);
    }

    private async ValueTask<string> PredicateOfAsync(
        TableRef probeTable,
        string condition,
        CancellationToken cancellationToken
    )
    {
        var probeIndexName = $"goodb_i_{Guid.NewGuid().ToString("N")[..16]}";

        await ExecuteAsync(
                $"CREATE INDEX {Renderer.Quote(probeIndexName)} ON {Renderer.QualifyTable(probeTable)} "
                    + $"((true)) WHERE {condition}",
                cancellationToken
            )
            .ConfigureAwait(false);

        return await ReadProbePredicateAsync(probeIndexName, cancellationToken)
            .ConfigureAwait(false);
    }

    private ValueTask<int> ExecuteAsync(string sql, CancellationToken cancellationToken) =>
        session.ExecuteAsync(new AdmittedStatement(new SqlStatement(sql)), cancellationToken);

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

    private async ValueTask<string> ReadProbePredicateAsync(
        string probeIndexName,
        CancellationToken cancellationToken
    )
    {
        var statement = new SqlStatement(ProbePredicate, writer => writer.Write(1, probeIndexName));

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
