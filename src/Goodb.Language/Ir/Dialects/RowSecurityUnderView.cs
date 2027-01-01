using System.Collections.Generic;
using System.Linq;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// Asks PostgreSQL for the tables with row level security under what a materialized view reads (099): it keeps what its
/// owner read, for everyone who may read it. What another makes is known there alone.
/// </summary>
internal static class RowSecurityUnderView
{
    /// <summary>The code of the refusal, which <c>RAISE</c> starts its message with.</summary>
    public const string Code = "ORM699";

    // It stands in a literal of SQL, which 'dropped' interrupts.
    private const string LetItRun =
        "Drop the view in a migration before it, with ' || dropped || ', or turn row level security off again; then run it once more";

    private const string Advice = "it would show the rows of every tenant; remove '@materialized'";

    // From each relation through every view under it. PostgreSQL knows what a view reads by its oid, whatever it is called now.
    private const string Under =
        "JOIN pg_catalog.pg_class v ON v.oid = way.relation AND v.relkind IN ('v', 'm') "
        + "JOIN pg_catalog.pg_rewrite r ON r.ev_class = v.oid "
        + "JOIN pg_catalog.pg_depend d ON d.classid = 'pg_catalog.pg_rewrite'::pg_catalog.regclass AND d.objid = r.oid "
        + "AND d.refclassid = 'pg_catalog.pg_class'::pg_catalog.regclass AND d.refobjid <> v.oid) ";

    // A policy of a parent or of a partition that no view names does not hold for who reads the other one.
    private const string Found =
        "SELECT n.nspname::text, t.relname::text, max(way.said), way.reader, way.view_name FROM way "
        + "JOIN pg_catalog.pg_class t ON t.oid = way.relation AND t.relkind IN ('r', 'p') AND t.relrowsecurity "
        + "JOIN pg_catalog.pg_namespace n ON n.oid = t.relnamespace GROUP BY 1, 2, 4, 5 ORDER BY 5, 1, 2";

    /// <summary>
    /// A row for each table that has it under a materialized view that is there, in order: its schema, its name, what it is read
    /// through, which is empty for one that is read without anything external, and the view, as the project names it and with
    /// its module. It starts at the view and not at the names that it was made with, which may be those of others now.
    /// </summary>
    public static string Question(IReadOnlyList<KeptRows> views)
    {
        var roots = views.Select(x =>
            $"({Literal(Named(x.Name))}, {Literal(x.View)}, {Literal(NameOf(x))})"
        );

        var external = views
            .SelectMany(x =>
                x.Reads.Select(y =>
                    $"({Literal(Named(y.Name))}, {Literal(y.Declaration)}, {Literal(NameOf(x))})"
                )
            )
            .ToList();

        var declared =
            external.Count == 0
                ? string.Empty
                : "declared AS (SELECT pg_catalog.to_regclass(other.name)::oid AS relation, other.said, other.view_name "
                    + $"FROM (VALUES {string.Join(", ", external)}) AS other(name, said, view_name)), ";

        var said =
            external.Count == 0
                ? "way.said"
                : "CASE WHEN way.said <> '' THEN way.said ELSE coalesce((SELECT max(declared.said) FROM declared "
                    + "WHERE declared.relation = d.refobjid AND declared.view_name = way.view_name), '') END";

        return $"WITH RECURSIVE {declared}way AS (SELECT c.oid AS relation, ''::text AS said, root.reader, root.view_name "
            + $"FROM (VALUES {string.Join(", ", roots)}) AS root(name, reader, view_name) "
            + "JOIN pg_catalog.pg_class c ON c.oid = pg_catalog.to_regclass(root.name) AND c.relkind = 'm' "
            + $"UNION SELECT d.refobjid, {said}, way.reader, way.view_name FROM way {Under}{Found}";
    }

    // As above, of one that is not there: only what its query will name is known.
    private static string QuestionBefore(KeptRows view)
    {
        var roots = view
            .Reads.Select(x => (x.Name, x.Declaration))
            .Concat(view.OwnReads.Select(x => (Name: x, Declaration: string.Empty)))
            .Select(x => $"({Literal(Named(x.Name))}, {Literal(x.Declaration)})");

        return "WITH RECURSIVE way AS (SELECT pg_catalog.to_regclass(root.name)::oid AS relation, root.said, "
            + $"{Literal(view.View)}::text AS reader, {Literal(NameOf(view))}::text AS view_name "
            + $"FROM (VALUES {string.Join(", ", roots)}) AS root(name, said) "
            + $"UNION SELECT d.refobjid, way.said, way.reader, way.view_name FROM way {Under}{Found}";
    }

    /// <summary>What is said of a table that has it.</summary>
    /// <param name="view">The materialized view, as the project names it.</param>
    /// <param name="table">The table, as PostgreSQL quotes it.</param>
    /// <param name="through">What it is read through, or empty.</param>
    public static string Message(string view, string table, string through) =>
        Said(view, table, Way(through));

    /// <summary>What is said of it where the project has a plain view, and the database one that keeps its rows.</summary>
    /// <param name="view">The view, as the project names it.</param>
    /// <param name="table">The table, as PostgreSQL quotes it.</param>
    /// <param name="through">What it is read through, or empty.</param>
    public static string MessageOfPlain(string view, string table, string through) =>
        $"'{view}' is materialized in the database alone and reads {table}{Way(through)}, and that table has row level security: "
        + "it would show the rows of every tenant; drop it, with every view that reads it, run the 'CREATE VIEW' that 'goodb migration script' writes, and give the grants again, which go with a view";

    private static string Way(string through) =>
        through.Length == 0 ? string.Empty : $" through '{through}'";

    /// <summary>The body of the block that fails, before the view is made, with every table that has it.</summary>
    public static string RefusalBefore(KeptRows view) =>
        Refusal(QuestionBefore(view), advice: string.Empty);

    /// <summary>The body of the block that fails with every table that has it under those that are there.</summary>
    public static string RefusalUnder(IReadOnlyList<KeptRows> views, RowSecurityAsked asked) =>
        Refusal(Question(views), AdviceOf(views, asked));

    // What is joined to the message, in SQL.
    private static string AdviceOf(IReadOnlyList<KeptRows> views, RowSecurityAsked asked) =>
        asked switch
        {
            RowSecurityAsked.BeforeItsStatements =>
                " || chr(10) || 'This is asked before its first statement. " + LetItRun + ".'",
            RowSecurityAsked.AfterItsStatements =>
                " || chr(10) || 'What ran of it stays, and it is not recorded. "
                    + LetItRun
                    + ". It starts from its first statement then, so each has to bear running twice.'",
            RowSecurityAsked.ByEnsureCreated =>
                " || chr(10) || 'The view that is there stays until it is dropped. Once ''@materialized'' is removed, drop it, with "
                    + "every view that reads it. EnsureCreated makes those of the project again, without the privileges that they had; "
                    + "keep the definition of any other first: ' || "
                    + $"({DropsOf(views)})",
            _ => string.Empty,
        };

    // Each view that reads one of these goes before it, as PostgreSQL drops none that another reads. Two views may read each
    // other there, so each way ends where it comes back. A rule of a table reads too, and the table is not to be dropped.
    private static string DropsOf(IReadOnlyList<KeptRows> views) =>
        "WITH RECURSIVE going AS (SELECT pg_catalog.to_regclass(root.name)::oid AS relation, ARRAY[pg_catalog.to_regclass(root.name)::oid] AS way "
        + $"FROM (VALUES {string.Join(", ", views.Select(x => $"({Literal(Named(x.Name))})"))}) AS root(name) "
        + "UNION ALL SELECT DISTINCT v.oid, going.way || v.oid FROM going "
        + "JOIN pg_catalog.pg_depend d ON d.classid = 'pg_catalog.pg_rewrite'::pg_catalog.regclass "
        + "AND d.refclassid = 'pg_catalog.pg_class'::pg_catalog.regclass AND d.refobjid = going.relation "
        + "JOIN pg_catalog.pg_rewrite r ON r.oid = d.objid "
        + "JOIN pg_catalog.pg_class v ON v.oid = r.ev_class AND v.relkind IN ('v', 'm') AND v.oid <> ALL (going.way)) "
        + "SELECT string_agg(format('DROP %s %I.%I;', CASE c.relkind WHEN 'm' THEN 'MATERIALIZED VIEW' ELSE 'VIEW' END, "
        + "n.nspname, c.relname), ' ' ORDER BY one.depth DESC, n.nspname, c.relname) "
        + "FROM (SELECT going.relation, max(cardinality(going.way)) AS depth FROM going GROUP BY 1) AS one "
        + "JOIN pg_catalog.pg_class c ON c.oid = one.relation JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace";

    private static string Refusal(string question, string advice)
    {
        // The places of 'format' stand where the message has the view, the table and what it is read through.
        var line = Literal(Said("%s", "\"%s\".\"%s\"", "%s"));

        return " DECLARE found text; dropped text; BEGIN "
            + $"SELECT string_agg(format({line}, reader, replace(schema_name, '\"', '\"\"'), replace(table_name, '\"', '\"\"'), "
            + "CASE said WHEN '' THEN '' ELSE ' through ''' || said || '''' END), chr(10)), "
            + "string_agg(DISTINCT '''drop view ' || view_name || '''', ', ') INTO found, dropped "
            + $"FROM ({question}) AS tables(schema_name, table_name, said, reader, view_name); "
            + $"IF found IS NOT NULL THEN RAISE EXCEPTION USING MESSAGE = '{Code}: ' || found{advice}; END IF; END ";
    }

    private static string Said(string view, string table, string way) =>
        $"'{view}' is materialized and reads {table}{way}, and that table has row level security: {Advice}";

    private static string Named(TableRef relation) =>
        PostgreSqlRenderer.Instance.QualifyTable(relation);

    private static string NameOf(KeptRows view) => $"{view.Module}.{view.View}";

    private static string Literal(string text) => "'" + text.Replace("'", "''") + "'";
}
