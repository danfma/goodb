using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Views;
using SqlStatement = Goodb.Abstractions.Querying.SqlStatement;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>
/// Looks in a PostgreSQL database for the views of the migrations (099). PostgreSQL keeps a query in words of its own, so
/// it is made to write both: that of the view, and that of a temporary one, in a transaction that is rolled back.
/// </summary>
internal sealed class PostgreSqlViewLookup(IDbSession session) : IViewLookup
{
    // One row for each of the named columns that is not there, or one with an empty name when all of them are.
    private const string Facts =
        "SELECT c.relkind::text, coalesce((SELECT o.option_value::boolean "
        + "FROM pg_catalog.pg_options_to_table(c.reloptions) o WHERE o.option_name = 'security_invoker'), false), "
        + "coalesce(lacking.name, '') FROM pg_catalog.pg_class c "
        + "JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace "
        + "LEFT JOIN LATERAL (SELECT declared.name FROM pg_catalog.unnest($3::text[]) AS declared(name) "
        + "WHERE NOT EXISTS (SELECT 1 FROM pg_catalog.pg_attribute a WHERE a.attrelid = c.oid "
        + "AND a.attname = declared.name::name AND a.attnum > 0 AND NOT a.attisdropped)) lacking ON true "
        + "WHERE n.nspname = $1::name AND c.relname = $2::name AND c.relkind <> 'i'";

    private const string IsSameQuery =
        "SELECT pg_catalog.pg_get_viewdef($1::regclass) = pg_catalog.pg_get_viewdef($2::regclass)";

    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    /// <inheritdoc/>
    public async ValueTask<ViewFindings> LookForAsync(
        ResolvedView view,
        bool comparesQueries,
        CancellationToken cancellationToken
    )
    {
        var name = Renderer.QualifyTable(view.Name);
        var facts = new List<(string Kind, bool IsOfTheReader, string Lacking)>();

        var statement = new SqlStatement(
            Facts,
            writer =>
            {
                writer.Write(1, view.Name.Schema!);
                writer.Write(2, view.Name.Name);
                writer.WriteArray(3, view.Columns.ToArray());
            }
        );

        var rows = session.QueryAsync(
            new AdmittedStatement(statement),
            static x => (x.GetValue<string>(0), x.GetValue<bool>(1), x.GetValue<string>(2)),
            cancellationToken
        );

        await foreach (var row in rows.ConfigureAwait(false))
        {
            facts.Add(row);
        }

        if (facts.Count == 0)
        {
            return new ViewFindings(name, IsThere: false);
        }

        var found = new ViewFindings(name, IsThere: true);

        if (facts[0].Kind != "v")
        {
            return found with
            {
                Differences =
                [
                    $"{name} is {KindOf(facts[0].Kind)}, and the migrations made a view.",
                ],
            };
        }

        var differences = new List<string>();

        var lacking = facts
            .Where(x => x.Lacking.Length > 0)
            .Select(x => $"\"{x.Lacking}\"")
            .ToList();

        if (lacking.Count > 0)
        {
            differences.Add(
                $"The view {name} lacks the columns {string.Join(", ", lacking)}. Drop it, and run the 'CREATE VIEW' that "
                    + "'goodb migration script' writes."
            );
        }

        if (!facts[0].IsOfTheReader)
        {
            differences.Add(
                $"The view {name} has no 'security_invoker', so it shows what its owner may read, whatever the policies "
                    + $"say of who asks. Run ALTER VIEW {name} SET (security_invoker = true);"
            );
        }

        return found with
        {
            Differences = differences,
            Warning =
                comparesQueries && lacking.Count == 0
                    ? await QueryWarningAsync(view, name, cancellationToken).ConfigureAwait(false)
                    : null,
        };
    }

    private async ValueTask<string?> QueryWarningAsync(
        ResolvedView view,
        string name,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await session.BeginAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbException failure)
        {
            return NotCompared(name, failure);
        }

        try
        {
            return await HasThatQueryAsync(view, name, cancellationToken).ConfigureAwait(false)
                ? null
                : $"The view {name} has another query than the one that the migrations made. Drop it, and run the "
                    + "'CREATE VIEW' that 'goodb migration script' writes.";
        }
        catch (DbException failure)
        {
            return NotCompared(name, failure);
        }
        finally
        {
            await session.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async ValueTask<bool> HasThatQueryAsync(
        ResolvedView view,
        string name,
        CancellationToken cancellationToken
    )
    {
        var probe = new TableRef("pg_temp", $"goodb_v_{Guid.NewGuid().ToString("N")[..16]}");

        // Against waiting behind an 'apply' that holds what the view reads.
        await ExecuteAsync("SET LOCAL lock_timeout = '1s'", cancellationToken)
            .ConfigureAwait(false);

        await ExecuteAsync(
                Renderer.CreateView(probe, view.Columns, view.Statement, view.Binds),
                cancellationToken
            )
            .ConfigureAwait(false);

        var statement = new SqlStatement(
            IsSameQuery,
            writer =>
            {
                writer.Write(1, name);
                writer.Write(2, Renderer.QualifyTable(probe));
            }
        );

        var rows = session.QueryAsync(
            new AdmittedStatement(statement),
            static x => x.GetValue<bool>(0),
            cancellationToken
        );

        await foreach (var row in rows.ConfigureAwait(false))
        {
            return row;
        }

        return false;
    }

    private ValueTask<int> ExecuteAsync(string sql, CancellationToken cancellationToken) =>
        session.ExecuteAsync(new AdmittedStatement(new SqlStatement(sql)), cancellationToken);

    private static string NotCompared(string name, DbException failure) =>
        $"The query of the view {name} was not compared with that of the migrations: {failure.Message}";

    private static string KindOf(string kind) =>
        kind switch
        {
            "r" or "p" => "a table",
            "m" => "a materialized view",
            "f" => "a foreign table",
            _ => "no view",
        };
}
