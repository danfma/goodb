using Goodb.SourceGeneration.Ir;

namespace Goodb.Migrations.Translation.PostgreSql;

/// <summary>A key and a <c>unique</c> are each an index in PostgreSQL, whose name is one of its schema.</summary>
internal static class PostgreSqlIndexes
{
    public static bool IsIndex(this ConstraintDef constraint) =>
        constraint.Kind is ConstraintIrKind.PrimaryKey or ConstraintIrKind.Unique;
}
