using Goodb.SourceGeneration.Parsing.Annotations;

namespace Goodb.SourceGeneration.Hovers;

/// <summary>What a schema annotation or entity rule does, as a hover says it.</summary>
internal static class AnnotationTelling
{
    public static (string Declaration, string Comment)? Of(string annotationName) =>
        annotationName switch
        {
            AnnotationCatalog.WhenDeleted => (
                "@when_deleted(delete | null | restrict)",
                "Sets the foreign key ON DELETE action: delete emits ON DELETE CASCADE; "
                    + "null emits ON DELETE SET NULL (or ON DELETE SET NULL (cleared_columns) on PostgreSQL 15+ "
                    + "when some foreign key columns are required shared members); restrict emits ON DELETE RESTRICT. "
                    + "Database-level actions bypass row-level security policies and do not increment @concurrency."
            ),
            AnnotationCatalog.CheckedAt => (
                "@checked_at(commit)",
                "The foreign key is checked at the end of the transaction and not by each statement: "
                    + "DEFERRABLE INITIALLY DEFERRED. The commit then fails, or the statement where no transaction "
                    + "is open. Two rows that need each other can be written in one transaction."
            ),
            AnnotationCatalog.ForeignKey => (
                "@foreign_key(name: \"...\")",
                "Names the foreign key of the reference, as it is written, in place of the derived "
                    + "{table}_{column}_fkey. Its columns and its target are those of the reference; "
                    + "'@when_deleted' says its ON DELETE action."
            ),
            AnnotationCatalog.Materialized => (
                "@materialized",
                "The view keeps its rows on PostgreSQL (CREATE MATERIALIZED VIEW): a query reads those of the last "
                    + "'refresh', and 'rules' gives it a key and indexes. It has no row security, so it is refused over "
                    + "a table with a policy. On SQLite it is a view as any other, whose rows are the present ones."
            ),
            AnnotationCatalog.Stored => (
                "@stored",
                "The table keeps the computed member in a column that the database computes when the row is written: "
                    + "GENERATED ALWAYS AS (...) STORED. What reads the member reads the column, so an index over it serves a "
                    + "role that a policy holds too. Nobody writes it, and no unit gives another result. A change of the "
                    + "body makes the column again, which writes the table again and locks it meanwhile."
            ),
            AnnotationCatalog.Pure => (
                "@pure",
                "In one statement, two calls of the function with the same arguments give the same result, and a call "
                    + "changes nothing: STABLE or IMMUTABLE on PostgreSQL, where a function that says nothing is VOLATILE. "
                    + "The build believes it, and writes the call where its value is read."
            ),
            _ => null,
        };

    public static (string Declaration, string Comment)? OfRule(string ruleName) =>
        ruleName switch
        {
            "primary" => (
                "primary(member, ... [, name: \"...\"])",
                "Declares a composite primary key of the entity over the named members. "
                    + "Of a materialized view it is a unique index, and no key."
            ),
            AnnotationCatalog.Unique => (
                "unique(member, ... [, where: condition] [, across_tenants: true] [, name: \"...\"])",
                "Declares a unique constraint (or a partial unique index when 'where:' is given) over the named members. "
                    + "'across_tenants: true' says that it is meant for the rows of every tenant, and turns off the warning that it "
                    + "lacks what the policy compares."
            ),
            "check" => (
                "check(condition [, name: \"...\"])",
                "Declares a CHECK constraint on the entity's table."
            ),
            AnnotationCatalog.Index => (
                "index(member [desc], ... [, where: condition] [, name: \"...\"])",
                "Declares an index on the entity's table. Use 'postgres::index' for PostgreSQL-only options such as 'using:' or 'include:'."
            ),
            AnnotationCatalog.NoOverlap => (
                "postgres::no_overlap(start, end [, per: member] [, where: condition] [, includes_end: true] [, across_tenants: true] [, name: \"...\"])",
                "Refuses a row whose period, from the start on and before the end, shares a moment with that of another row "
                    + "that has the members of 'per:' alike: EXCLUDE USING gist, of PostgreSQL alone. It needs "
                    + "'check(start < end)', and 'per:' needs 'postgres::extension btree_gist'. With 'includes_end: true' the last "
                    + "day of two members of Date belongs to the period, and 'check(start <= end)' is enough. 'across_tenants: true' says that it is meant for the "
                    + "rows of every tenant."
            ),
            AnnotationCatalog.Policy => (
                "policy(condition [, name: \"...\"])",
                "Declares a row-level security policy on the entity's table. Use 'postgres::policy' for PostgreSQL-only policies or options ('to:', 'for:', 'force:')."
            ),
            _ => null,
        };
}
