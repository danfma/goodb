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

    private const string BothQueries =
        "SELECT pg_catalog.pg_get_viewdef($1::regclass), pg_catalog.pg_get_viewdef($2::regclass)";

    // From the view through every view that it reads. PostgreSQL asks for the rights of a table by the view that reads it
    // directly, whatever the views over that one have, so each step has that view when it reads with the rights of its
    // owner. One that keeps rows counts wherever it stands, and is named first: what it holds was read by nobody who asks.
    private const string UnheldReads =
        "WITH RECURSIVE way AS (SELECT c.oid AS relation, NULL::oid AS of_owner, NULL::oid AS stored "
        + "FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace "
        + "WHERE n.nspname = $1::name AND c.relname = $2::name AND c.relkind IN ('v', 'm') "
        + "UNION SELECT d.refobjid, CASE WHEN v.relkind = 'v' AND NOT coalesce("
        + "(SELECT o.option_value::boolean FROM pg_catalog.pg_options_to_table(v.reloptions) o "
        + "WHERE o.option_name = 'security_invoker'), false) THEN v.oid END, "
        + "coalesce(way.stored, CASE WHEN v.relkind = 'm' THEN v.oid END) "
        + "FROM way JOIN pg_catalog.pg_class v ON v.oid = way.relation AND v.relkind IN ('v', 'm') "
        + "JOIN pg_catalog.pg_rewrite r ON r.ev_class = v.oid "
        + "JOIN pg_catalog.pg_depend d ON d.classid = 'pg_catalog.pg_rewrite'::regclass AND d.objid = r.oid "
        + "AND d.refclassid = 'pg_catalog.pg_class'::regclass AND d.refobjid <> v.oid) "
        + "SELECT DISTINCT tn.nspname::text, t.relname::text, wn.nspname::text, w.relname::text, "
        + "way.stored IS NOT NULL FROM way "
        + "JOIN pg_catalog.pg_class t ON t.oid = way.relation AND t.relkind IN ('r', 'p') AND t.relrowsecurity "
        + "JOIN pg_catalog.pg_namespace tn ON tn.oid = t.relnamespace "
        + "JOIN pg_catalog.pg_class w ON w.oid = coalesce(way.stored, way.of_owner) "
        + "JOIN pg_catalog.pg_namespace wn ON wn.oid = w.relnamespace ORDER BY 1, 2, 3, 4";

    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    /// <inheritdoc/>
    public async ValueTask<ViewFindings> LookForAsync(
        ResolvedView view,
        bool comparesQueries,
        CancellationToken cancellationToken
    )
    {
        var name = Renderer.QualifyTable(view.Name);

        if (await FactsOfAsync(view, cancellationToken).ConfigureAwait(false) is not { } facts)
        {
            return new ViewFindings(name, IsThere: false);
        }

        var found = new ViewFindings(name, IsThere: true);

        if (facts.Kind != "v")
        {
            return found with
            {
                Differences = [$"{name} is {KindOf(facts.Kind)}, and the migrations made a view."],
            };
        }

        var differences = new List<string>();
        var lacking = facts.Lacking;

        if (lacking.Count > 0)
        {
            differences.Add(
                $"The view {name} lacks the columns {string.Join(", ", lacking)}. Drop it, and run the 'CREATE VIEW' that "
                    + "'goodb migration script' writes."
            );
        }

        if (!facts.IsOfTheReader)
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

    /// <inheritdoc/>
    public async ValueTask<string?> UnadoptedAsync(
        ResolvedView view,
        CancellationToken cancellationToken
    )
    {
        var name = Renderer.QualifyTable(view.Name);

        if (await FactsOfAsync(view, cancellationToken).ConfigureAwait(false) is not { } facts)
        {
            return $"the view {name} is not there";
        }

        var otherwise = $"{name} is not the view of the file: ";

        if (facts.Kind != "v")
        {
            return $"{otherwise}it is {KindOf(facts.Kind)}";
        }

        if (facts.Lacking.Count > 0)
        {
            return $"{otherwise}it lacks the columns {string.Join(", ", facts.Lacking)}";
        }

        if (!facts.IsOfTheReader)
        {
            return $"{otherwise}it has no 'security_invoker'; run 'ALTER VIEW {name} SET (security_invoker = true)'";
        }

        return await CompareAsync(view, name, cancellationToken).ConfigureAwait(false) switch
        {
            ViewQueries.NotCompared(var reason) =>
                $"{otherwise}its query could not be compared: {reason}",
            ViewQueries.Compared { AreSame: false } queries =>
                $"{otherwise}its query is another one.\n  In the database:{queries.Actual}\n  In the file:{queries.Declared}",
            _ => null,
        };
    }

    /// <inheritdoc/>
    public async ValueTask<IReadOnlyList<string>> UnheldReadsAsync(
        TableRef view,
        CancellationToken cancellationToken
    )
    {
        var name = Renderer.QualifyTable(view);
        var said = new List<string>();

        var statement = new SqlStatement(
            UnheldReads,
            writer =>
            {
                writer.Write(1, view.Schema!);
                writer.Write(2, view.Name);
            }
        );

        var rows = session.QueryAsync(
            new AdmittedStatement(statement),
            static x =>
                (
                    Table: new TableRef(x.GetValue<string>(0), x.GetValue<string>(1)),
                    Way: new TableRef(x.GetValue<string>(2), x.GetValue<string>(3)),
                    IsStored: x.GetValue<bool>(4)
                ),
            cancellationToken
        );

        await foreach (var (table, way, isStored) in rows.ConfigureAwait(false))
        {
            var through = Renderer.QualifyTable(way);

            said.Add(
                $"The external view {name} reads {Renderer.QualifyTable(table)}, which has row level security, through "
                    + (
                        isStored
                            ? $"the materialized view {through}, which has none: it shows every row that the last refresh read."
                            : "a view without 'security_invoker': it shows what the owner of that view may read. Its owner "
                                + $"corrects it with 'ALTER VIEW {through} SET (security_invoker = true)'."
                    )
            );
        }

        return said;
    }

    private async ValueTask<ViewFacts?> FactsOfAsync(
        ResolvedView view,
        CancellationToken cancellationToken
    )
    {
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
            static x =>
                (
                    Kind: x.GetValue<string>(0),
                    IsOfTheReader: x.GetValue<bool>(1),
                    Lacking: x.GetValue<string>(2)
                ),
            cancellationToken
        );

        var found = default(ViewFacts);
        var lacking = new List<string>();

        await foreach (var row in rows.ConfigureAwait(false))
        {
            found ??= new ViewFacts(row.Kind, row.IsOfTheReader, lacking);

            if (row.Lacking.Length > 0)
            {
                lacking.Add($"\"{row.Lacking}\"");
            }
        }

        return found;
    }

    private async ValueTask<string?> QueryWarningAsync(
        ResolvedView view,
        string name,
        CancellationToken cancellationToken
    ) =>
        await CompareAsync(view, name, cancellationToken).ConfigureAwait(false) switch
        {
            ViewQueries.NotCompared(var reason) =>
                $"The query of the view {name} was not compared with that of the migrations: {reason}",
            ViewQueries.Compared { AreSame: false } =>
                $"The view {name} has another query than the one that the migrations made. Drop it, and run the "
                    + "'CREATE VIEW' that 'goodb migration script' writes.",
            _ => null,
        };

    private async ValueTask<ViewQueries> CompareAsync(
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
            return new ViewQueries.NotCompared(failure.Message);
        }

        try
        {
            return await QueriesOfAsync(view, name, cancellationToken).ConfigureAwait(false);
        }
        catch (DbException failure)
        {
            return new ViewQueries.NotCompared(failure.Message);
        }
        finally
        {
            await session.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async ValueTask<ViewQueries> QueriesOfAsync(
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
            BothQueries,
            writer =>
            {
                writer.Write(1, name);
                writer.Write(2, Renderer.QualifyTable(probe));
            }
        );

        var rows = session.QueryAsync(
            new AdmittedStatement(statement),
            static x => new ViewQueries.Compared(x.GetValue<string>(0), x.GetValue<string>(1)),
            cancellationToken
        );

        await foreach (var row in rows.ConfigureAwait(false))
        {
            return row;
        }

        return new ViewQueries.NotCompared("the database gave no text of it");
    }

    private ValueTask<int> ExecuteAsync(string sql, CancellationToken cancellationToken) =>
        session.ExecuteAsync(new AdmittedStatement(new SqlStatement(sql)), cancellationToken);

    private static string KindOf(string kind) =>
        kind switch
        {
            "r" or "p" => "a table",
            "m" => "a materialized view",
            "f" => "a foreign table",
            _ => "no view",
        };

    /// <param name="Kind">The <c>relkind</c> of what has the name.</param>
    /// <param name="IsOfTheReader">Whether it has <c>security_invoker</c>.</param>
    /// <param name="Lacking">The columns that it has not, quoted.</param>
    private sealed record ViewFacts(string Kind, bool IsOfTheReader, IReadOnlyList<string> Lacking);

    // The two queries in the words of PostgreSQL, or why they are not known.
    private abstract record ViewQueries
    {
        public sealed record Compared(string Actual, string Declared) : ViewQueries
        {
            public bool AreSame => Actual == Declared;
        }

        public sealed record NotCompared(string Reason) : ViewQueries;
    }
}
