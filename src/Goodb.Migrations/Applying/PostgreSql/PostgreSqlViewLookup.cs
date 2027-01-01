using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Views;
using SqlStatement = Goodb.Abstractions.Querying.SqlStatement;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>
/// Looks in a PostgreSQL database for the views of the migrations (099). PostgreSQL keeps a query in words of its own, so
/// it is made to write both: that of the view, and that of a temporary one, in a transaction that is rolled back. Where the
/// words differ, what it parsed of both says whether it is by the aliases alone (#337).
/// </summary>
internal sealed class PostgreSqlViewLookup(IDbSession session) : IViewLookup
{
    // One row for each of the named columns that is not there, or one with an empty name when all of them are.
    private const string Facts =
        "SELECT c.relkind::text, coalesce((SELECT o.option_value::boolean "
        + "FROM pg_catalog.pg_options_to_table(c.reloptions) o WHERE o.option_name = 'security_invoker'), false), "
        + "coalesce(lacking.name, ''), coalesce((SELECT pg_catalog.string_agg(o.option_name || '=' || o.option_value, ', ' "
        + "ORDER BY o.option_name) FROM pg_catalog.pg_options_to_table(c.reloptions) o "
        + "WHERE o.option_name <> 'security_invoker'), '') FROM pg_catalog.pg_class c "
        + "JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace "
        + "LEFT JOIN LATERAL (SELECT declared.name FROM pg_catalog.unnest($3::text[]) AS declared(name) "
        + "WHERE NOT EXISTS (SELECT 1 FROM pg_catalog.pg_attribute a WHERE a.attrelid = c.oid "
        + "AND a.attname = declared.name::name AND a.attnum > 0 AND NOT a.attisdropped)) lacking ON true "
        + "WHERE n.nspname = $1::name AND c.relname = $2::name AND c.relkind <> 'i'";

    private const string BothQueries =
        "SELECT pg_catalog.pg_get_viewdef($1::regclass), pg_catalog.pg_get_viewdef($2::regclass)";

    // The names of the columns are those of the relation: a column that was renamed has its old name in the rule.
    private const string BothTrees =
        "SELECT one.ev_action::text, one.ev_class::text, other.ev_action::text, other.ev_class::text "
        + "FROM pg_catalog.pg_rewrite one, pg_catalog.pg_rewrite other "
        + "WHERE one.ev_class = $1::regclass AND one.rulename = '_RETURN' "
        + "AND other.ev_class = $2::regclass AND other.rulename = '_RETURN' "
        + "AND (SELECT pg_catalog.array_agg(a.attname ORDER BY a.attnum) FROM pg_catalog.pg_attribute a "
        + "WHERE a.attrelid = one.ev_class AND a.attnum > 0) = "
        + "(SELECT pg_catalog.array_agg(a.attname ORDER BY a.attnum) FROM pg_catalog.pg_attribute a "
        + "WHERE a.attrelid = other.ev_class AND a.attnum > 0)";

    // What 'CREATE OR REPLACE VIEW' asks of the columns that are there: each keeps its place, its name and its type.
    private const string KeepsColumns =
        "SELECT NOT EXISTS (SELECT 1 FROM pg_catalog.pg_attribute a LEFT JOIN pg_catalog.pg_attribute d "
        + "ON d.attrelid = $2::regclass AND d.attnum = a.attnum WHERE a.attrelid = $1::regclass AND a.attnum > 0 "
        + "AND (d.attname IS DISTINCT FROM a.attname OR d.atttypid <> a.atttypid OR d.atttypmod <> a.atttypmod "
        + "OR d.attcollation <> a.attcollation))";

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

        if (facts.Kind != RelationKindOf(view))
        {
            return found with
            {
                Differences =
                [
                    $"{name} is {KindOf(facts.Kind)}, and the migrations made {KindOf(RelationKindOf(view))}.",
                ],
            };
        }

        var differences = new List<string>();
        var lacking = facts.Lacking;

        if (lacking.Count > 0)
        {
            differences.Add(
                await LackingAsync(view, name, facts, comparesQueries, cancellationToken)
                    .ConfigureAwait(false)
            );
        }

        if (!view.IsMaterialized && !facts.IsOfTheReader)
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
                    ? await QueryWarningAsync(view, name, facts, cancellationToken)
                        .ConfigureAwait(false)
                    : null,
        };
    }

    // Without a look at the types of the columns, both ways to correct it are told.
    private async ValueTask<string> LackingAsync(
        ResolvedView view,
        string name,
        ViewFacts facts,
        bool comparesQueries,
        CancellationToken cancellationToken
    )
    {
        var replacement =
            comparesQueries && !view.IsMaterialized
                ? ReplacementOf(
                    await CompareAsync(view, name, cancellationToken).ConfigureAwait(false)
                )
                : ViewReplacement.NotKnown;

        return $"The view {name} lacks the columns {string.Join(", ", facts.Lacking)}. "
            + PostgreSqlViewCorrection.Of(view, replacement, facts.OtherOptions);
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

        if (facts.Kind != RelationKindOf(view))
        {
            return $"{otherwise}it is {KindOf(facts.Kind)}";
        }

        if (facts.Lacking.Count > 0)
        {
            return $"{otherwise}it lacks the columns {string.Join(", ", facts.Lacking)}";
        }

        if (!view.IsMaterialized && !facts.IsOfTheReader)
        {
            return $"{otherwise}it has no 'security_invoker'; run 'ALTER VIEW {name} SET (security_invoker = true)'";
        }

        var difference = await CompareAsync(view, name, cancellationToken)
            .ConfigureAwait(false) switch
        {
            ViewQueries.NotCompared(var reason) => $"its query could not be compared: {reason}",
            ViewQueries.Compared { AreSame: false } queries =>
                $"its query is another one.\n  In the database:{queries.Actual}\n  In the file:{queries.Declared}",
            _ => await IndexDifferenceAsync(view, cancellationToken).ConfigureAwait(false),
        };

        return difference is null ? null : otherwise + difference;
    }

    /// <inheritdoc/>
    public string CreationOf(ResolvedView view) =>
        view.IsMaterialized ? "CREATE MATERIALIZED VIEW" : "CREATE VIEW";

    /// <inheritdoc/>
    public async ValueTask<IReadOnlyList<string>> RowSecurityUnderAsync(
        IReadOnlyList<ResolvedView> views,
        CancellationToken cancellationToken
    ) =>
        [
            .. await RowSecurityUnderAsync(
                    [.. views.Where(x => x.IsMaterialized).Select(x => x.KeptRows)],
                    RowSecurityUnderView.Message,
                    cancellationToken
                )
                .ConfigureAwait(false),
            .. await RowSecurityUnderAsync(
                    [.. views.Where(x => !x.IsMaterialized).Select(x => x.KeptRows)],
                    RowSecurityUnderView.MessageOfPlain,
                    cancellationToken
                )
                .ConfigureAwait(false),
        ];

    private async ValueTask<IReadOnlyList<string>> RowSecurityUnderAsync(
        IReadOnlyList<KeptRows> kept,
        Func<string, string, string, string> message,
        CancellationToken cancellationToken
    )
    {
        if (kept.Count == 0)
        {
            return [];
        }

        var statement = new SqlStatement(RowSecurityUnderView.Question(kept));

        var rows = session.QueryAsync(
            new AdmittedStatement(statement),
            static x =>
                (
                    Table: new TableRef(x.GetValue<string>(0), x.GetValue<string>(1)),
                    Through: x.GetValue<string>(2),
                    View: x.GetValue<string>(3)
                ),
            cancellationToken
        );

        var said = new List<string>();

        await foreach (var (table, through, view) in rows.ConfigureAwait(false))
        {
            said.Add(message(view, Renderer.QualifyTable(table), through));
        }

        return said;
    }

    // The first of its indexes that the database has otherwise.
    private async ValueTask<string?> IndexDifferenceAsync(
        ResolvedView view,
        CancellationToken cancellationToken
    )
    {
        var indexes = new PostgreSqlIndexLookup(session);

        foreach (var index in view.IndexesIn(Renderer))
        {
            var found = await indexes
                .LookForAsync(view.Name, index, cancellationToken, compareCondition: true)
                .ConfigureAwait(false);

            if (found.Differences.Count > 0)
            {
                return $"of its index {found.Index}, {string.Join("; ", found.Differences)}";
            }

            if (found.Condition is { } condition)
            {
                return found.SaidOf(condition);
            }
        }

        return null;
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
                    Lacking: x.GetValue<string>(2),
                    OtherOptions: x.GetValue<string>(3)
                ),
            cancellationToken
        );

        var found = default(ViewFacts);
        var lacking = new List<string>();

        await foreach (var row in rows.ConfigureAwait(false))
        {
            found ??= new ViewFacts(row.Kind, row.IsOfTheReader, lacking, row.OtherOptions);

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
        ViewFacts facts,
        CancellationToken cancellationToken
    ) =>
        await CompareAsync(view, name, cancellationToken).ConfigureAwait(false) switch
        {
            ViewQueries.NotCompared(var reason) =>
                $"The query of the view {name} was not compared with that of the migrations: {reason}",
            ViewQueries.Compared { AreSame: false } queries =>
                $"The view {name} has another query than the one that the migrations made. "
                    + PostgreSqlViewCorrection.Of(view, queries.Replacement, facts.OtherOptions),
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
        var probe = NewProbe();

        // Against waiting behind an 'apply' that holds what the view reads.
        await ExecuteAsync("SET LOCAL lock_timeout = '1s'", cancellationToken)
            .ConfigureAwait(false);

        await ExecuteAsync(
                Renderer.CreateView(
                    probe,
                    view.Columns,
                    view.Statement,
                    view.Binds,
                    isMaterialized: false
                ),
                cancellationToken
            )
            .ConfigureAwait(false);

        var other = Renderer.QualifyTable(probe);

        if (
            await TextsOfAsync(name, other, cancellationToken).ConfigureAwait(false) is not { } both
        )
        {
            return new ViewQueries.NotCompared("the database gave no text of it");
        }

        return new ViewQueries.Compared(both.Actual, both.Declared)
        {
            Replacement = await KeepsColumnsAsync(name, other, cancellationToken)
                .ConfigureAwait(false)
                ? ViewReplacement.Taken
                : ViewReplacement.Refused,
            AreSame =
                both.Actual == both.Declared
                || await DifferInAliasesAloneAsync(name, other, cancellationToken)
                    .ConfigureAwait(false)
                || await DifferInCoalesceAloneAsync(both, cancellationToken).ConfigureAwait(false),
        };
    }

    private async ValueTask<ViewTexts?> TextsOfAsync(
        string name,
        string probe,
        CancellationToken cancellationToken
    )
    {
        var rows = session.QueryAsync(
            new AdmittedStatement(OfBoth(BothQueries, name, probe)),
            static x => new ViewTexts(x.GetValue<string>(0), x.GetValue<string>(1)),
            cancellationToken
        );

        return await FirstOrNullAsync(rows).ConfigureAwait(false);
    }

    // PostgreSQL reads both again, with one COALESCE for each chain, and says whether they are of one tree.
    private async ValueTask<bool> DifferInCoalesceAloneAsync(
        ViewTexts texts,
        CancellationToken cancellationToken
    )
    {
        var joined = new ViewTexts(
            CoalesceText.Joined(texts.Actual, DatabaseName.PostgreSql),
            CoalesceText.Joined(texts.Declared, DatabaseName.PostgreSql)
        );

        if (joined == texts)
        {
            return false;
        }

        var actual = await ProbeOfAsync(joined.Actual, cancellationToken).ConfigureAwait(false);
        var declared = await ProbeOfAsync(joined.Declared, cancellationToken).ConfigureAwait(false);

        return await DifferInAliasesAloneAsync(actual, declared, cancellationToken)
            .ConfigureAwait(false);
    }

    private async ValueTask<string> ProbeOfAsync(string query, CancellationToken cancellationToken)
    {
        var name = Renderer.QualifyTable(NewProbe());

        await ExecuteAsync($"CREATE VIEW {name} AS {query}", cancellationToken)
            .ConfigureAwait(false);

        return name;
    }

    private async ValueTask<bool> DifferInAliasesAloneAsync(
        string name,
        string probe,
        CancellationToken cancellationToken
    )
    {
        var rows = session.QueryAsync(
            new AdmittedStatement(OfBoth(BothTrees, name, probe)),
            static x =>
                (
                    Actual: PostgreSqlViewTree.From(x.GetValue<string>(0), x.GetValue<string>(1)),
                    Declared: PostgreSqlViewTree.From(x.GetValue<string>(2), x.GetValue<string>(3))
                ),
            cancellationToken
        );

        return await FirstOrNullAsync(rows).ConfigureAwait(false) is { } trees
            && trees.Actual == trees.Declared;
    }

    private async ValueTask<bool> KeepsColumnsAsync(
        string name,
        string probe,
        CancellationToken cancellationToken
    )
    {
        var rows = session.QueryAsync(
            new AdmittedStatement(OfBoth(KeepsColumns, name, probe)),
            static x => x.GetValue<bool>(0),
            cancellationToken
        );

        return await FirstOrNullAsync(rows).ConfigureAwait(false) is true;
    }

    private static SqlStatement OfBoth(string sql, string name, string probe) =>
        new(
            sql,
            writer =>
            {
                writer.Write(1, name);
                writer.Write(2, probe);
            }
        );

    private static async ValueTask<T?> FirstOrNullAsync<T>(IAsyncEnumerable<T> rows)
        where T : struct
    {
        await foreach (var row in rows.ConfigureAwait(false))
        {
            return row;
        }

        return null;
    }

    private ValueTask<int> ExecuteAsync(string sql, CancellationToken cancellationToken) =>
        session.ExecuteAsync(new AdmittedStatement(new SqlStatement(sql)), cancellationToken);

    private static ViewReplacement ReplacementOf(ViewQueries queries) =>
        queries is ViewQueries.Compared compared ? compared.Replacement : ViewReplacement.NotKnown;

    private static TableRef NewProbe() =>
        new("pg_temp", $"goodb_v_{Guid.NewGuid().ToString("N")[..16]}");

    private static string RelationKindOf(ResolvedView view) => view.IsMaterialized ? "m" : "v";

    private static string KindOf(string kind) =>
        kind switch
        {
            "v" => "a view",
            "r" or "p" => "a table",
            "m" => "a materialized view",
            "f" => "a foreign table",
            _ => "no view",
        };

    /// <param name="Kind">The <c>relkind</c> of what has the name.</param>
    /// <param name="IsOfTheReader">Whether it has <c>security_invoker</c>.</param>
    /// <param name="Lacking">The columns that it has not, quoted.</param>
    /// <param name="OtherOptions">Those that it has beside <c>security_invoker</c>, or empty.</param>
    private sealed record ViewFacts(
        string Kind,
        bool IsOfTheReader,
        IReadOnlyList<string> Lacking,
        string OtherOptions
    );

    private readonly record struct ViewTexts(string Actual, string Declared);

    // The two queries in the words of PostgreSQL, or why they are not known.
    private abstract record ViewQueries
    {
        /// <param name="Actual">That of the database.</param>
        /// <param name="Declared">That of the migrations.</param>
        public sealed record Compared(string Actual, string Declared) : ViewQueries
        {
            public required bool AreSame { get; init; }

            public required ViewReplacement Replacement { get; init; }
        }

        public sealed record NotCompared(string Reason) : ViewQueries;
    }
}
