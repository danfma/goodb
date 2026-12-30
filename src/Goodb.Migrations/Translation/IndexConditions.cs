using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.Translation;

/// <summary>What the condition of an index (063) reads, as a database writes it.</summary>
internal static class IndexConditions
{
    /// <summary>Whether the condition of the index may read the column.</summary>
    public static bool Reads(IndexDef index, string column, SqlDialectRendererBase renderer) =>
        index.Condition switch
        {
            null => false,
            // SQL is not read (061): one that may name the column is taken to read it.
            SqlCondition sql => sql.Sql.MayName(column),
            { } condition => renderer
                .IndexCondition(condition)
                .Contains($"\"{column}\"", StringComparison.Ordinal),
        };

    /// <summary>Whether the condition of a <c>check</c> may read the column.</summary>
    public static bool Reads(
        ConstraintDef constraint,
        string column,
        SqlDialectRendererBase renderer
    ) =>
        constraint.Condition switch
        {
            null => false,
            SqlCondition sql => sql.Sql.MayName(column),
            _ => renderer
                .CheckCondition(constraint)
                .Contains($"\"{column}\"", StringComparison.Ordinal),
        };
}
