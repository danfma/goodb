using Goodb.SourceGeneration.Parsing.Annotations;

namespace Goodb.SourceGeneration.Hovers;

/// <summary>What a schema annotation does, as a hover says it.</summary>
internal static class AnnotationTelling
{
    public static (string Declaration, string Comment)? Of(string annotationName) =>
        annotationName switch
        {
            AnnotationCatalog.ForeignKey => (
                "@foreign_key(columns, on_delete: \"cascade\" | \"set_null\" | \"restrict\", name: \"…\") -> Target(columns)",
                "Declares a foreign key constraint without a navigation member (076). "
                    + "The right side must be the target's primary key or a '@unique' over exactly those columns. "
                    + "Database-level checks and actions bypass row-level security policies."
            ),
            AnnotationCatalog.WhenDeleted => (
                "@when_deleted(delete | null)",
                "Sets the foreign key ON DELETE action: delete emits ON DELETE CASCADE; "
                    + "null emits ON DELETE SET NULL (or ON DELETE SET NULL (own_columns) on PostgreSQL 15+ "
                    + "when sharing columns of the owner). Database-level actions bypass row-level security "
                    + "policies and do not increment @concurrency."
            ),
            _ => null,
        };
}
