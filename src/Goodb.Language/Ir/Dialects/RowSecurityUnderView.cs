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

    private const string Advice = "it would show the rows of every tenant; remove '@materialized'";

    /// <summary>
    /// A row for each table that has it, in order: its schema, its name, and what it is read through, which is empty for
    /// one that is read without anything external. A relation that is not there has none.
    /// </summary>
    public static string Question(
        IReadOnlyList<ExternalRead> reads,
        IReadOnlyCollection<TableRef> ownReads
    )
    {
        var roots = reads
            .Select(x => (x.Name, x.Declaration))
            .Concat(ownReads.Select(x => (Name: x, Declaration: string.Empty)))
            .Select(x =>
                $"({Literal(PostgreSqlRenderer.Instance.QualifyTable(x.Name))}, {Literal(x.Declaration)})"
            );

        return "WITH RECURSIVE way AS (SELECT pg_catalog.to_regclass(root.name)::oid AS relation, root.said "
            + $"FROM (VALUES {string.Join(", ", roots)}) AS root(name, said) "
            + "UNION SELECT d.refobjid, way.said FROM way "
            + "JOIN pg_catalog.pg_class v ON v.oid = way.relation AND v.relkind IN ('v', 'm') "
            + "JOIN pg_catalog.pg_rewrite r ON r.ev_class = v.oid "
            + "JOIN pg_catalog.pg_depend d ON d.classid = 'pg_catalog.pg_rewrite'::pg_catalog.regclass AND d.objid = r.oid "
            + "AND d.refclassid = 'pg_catalog.pg_class'::pg_catalog.regclass AND d.refobjid <> v.oid) "
            + "SELECT n.nspname::text, t.relname::text, max(way.said) FROM way "
            + "JOIN pg_catalog.pg_class t ON t.oid = way.relation AND t.relkind IN ('r', 'p') AND t.relrowsecurity "
            + "JOIN pg_catalog.pg_namespace n ON n.oid = t.relnamespace GROUP BY 1, 2 ORDER BY 1, 2";
    }

    /// <summary>What is said of a table that has it.</summary>
    /// <param name="view">The materialized view, as the project names it.</param>
    /// <param name="table">The table, as PostgreSQL quotes it.</param>
    /// <param name="through">What it is read through, or empty.</param>
    public static string Message(string view, string table, string through) =>
        Said(view, table, through.Length == 0 ? string.Empty : $" through '{through}'");

    /// <summary>The body of the block that fails with the first of them.</summary>
    public static string Refusal(
        string view,
        IReadOnlyList<ExternalRead> reads,
        IReadOnlyCollection<TableRef> ownReads
    )
    {
        // The places of 'format' stand where the message has the table and what it is read through.
        var message = Said(Escaped(view), "\"%s\".\"%s\"", "%s");

        return " DECLARE held record; BEGIN "
            + $"SELECT schema_name, table_name, said INTO held FROM ({Question(reads, ownReads)}) AS tables(schema_name, table_name, said) LIMIT 1; "
            + $"IF held.table_name IS NOT NULL THEN RAISE EXCEPTION USING MESSAGE = format({Literal($"{Code}: {message}")}, "
            + "replace(held.schema_name, '\"', '\"\"'), replace(held.table_name, '\"', '\"\"'), CASE held.said WHEN '' THEN '' ELSE ' through ''' || held.said || '''' END); END IF; END ";
    }

    private static string Said(string view, string table, string way) =>
        $"'{view}' is materialized and reads {table}{way}, and that table has row level security: {Advice}";

    private static string Escaped(string text) => text.Replace("%", "%%");

    private static string Literal(string text) => "'" + text.Replace("'", "''") + "'";
}
