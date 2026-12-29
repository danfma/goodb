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

    private const string ProbePredicate =
        "SELECT coalesce(pg_catalog.pg_get_expr(i.indpred, i.indrelid), '') "
        + "FROM pg_catalog.pg_index i "
        + "JOIN pg_catalog.pg_class c ON c.oid = i.indexrelid "
        + "JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace "
        + "WHERE n.oid = pg_catalog.pg_my_temp_schema() AND c.relname = $1::name";

    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    private bool? _canCreateTempTable;

    public async ValueTask<string?> WarningAsync(
        IndexDef index,
        string actualCondition,
        string quotedTable,
        string quotedIndex,
        CancellationToken cancellationToken
    )
    {
        if (!await CanCreateTempTableAsync(cancellationToken).ConfigureAwait(false))
        {
            return NotComparedWithoutTemp(quotedTable, quotedIndex);
        }

        var suffix = Guid.NewGuid().ToString("N")[..16];
        var probeTable = new TableRef("pg_temp", $"goodb_p_{suffix}");
        var probeIndexName = $"goodb_i_{suffix}";
        var probeIndex = index with { Name = probeIndexName, IsUnique = false, Include = new([]) };

        var createTemp =
            $"CREATE TEMP TABLE {Renderer.Quote(probeTable.Name)} (LIKE {quotedTable}) ON COMMIT DROP";

        var createIndex = Renderer.Render(
            new CreateIndexStatement(probeTable, probeIndex, IfNotExists: false)
        );

        var isBegun = false;
        var isCreatingTemp = false;

        try
        {
            await session.BeginAsync(cancellationToken).ConfigureAwait(false);
            isBegun = true;

            isCreatingTemp = true;

            await session
                .ExecuteAsync(
                    new AdmittedStatement(new PreparedStatement(createTemp)),
                    cancellationToken
                )
                .ConfigureAwait(false);

            isCreatingTemp = false;

            await session
                .ExecuteAsync(
                    new AdmittedStatement(new PreparedStatement(createIndex)),
                    cancellationToken
                )
                .ConfigureAwait(false);

            var declaredCondition = await ReadProbePredicateAsync(probeIndexName, cancellationToken)
                .ConfigureAwait(false);

            return string.Equals(actualCondition, declaredCondition, StringComparison.Ordinal)
                ? null
                : $"The condition of index {quotedIndex} on {quotedTable} differs from the migrations: "
                    + $"database has {actualCondition}, migrations declare {declaredCondition}.";
        }
        catch (DbException failure)
        {
            if (IsMissingTempPrivilege(failure, isCreatingTemp))
            {
                _canCreateTempTable = false;

                return NotComparedWithoutTemp(quotedTable, quotedIndex);
            }

            return $"The condition of index {quotedIndex} on {quotedTable} was not compared: {failure.Message}";
        }
        finally
        {
            if (isBegun)
            {
                await session.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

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

    private static bool IsMissingTempPrivilege(DbException failure, bool isCreatingTemp) =>
        failure.SqlState == "25006"
        || (
            isCreatingTemp
            && failure.SqlState == "42501"
            && !failure.Message.Contains("schema", StringComparison.OrdinalIgnoreCase)
        );

    private static string NotComparedWithoutTemp(string quotedTable, string quotedIndex) =>
        $"The condition of index {quotedIndex} on {quotedTable} was not compared: "
        + "the role cannot create a temporary table.";
}
