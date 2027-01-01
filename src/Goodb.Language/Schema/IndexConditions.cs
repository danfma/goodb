using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The condition of a partial index, and when two of them are one.</summary>
internal static class IndexConditions
{
    /// <summary>
    /// The condition of <paramref name="index"/>; null without one, and where it is not valid, which
    /// <paramref name="diagnostics"/> then says.
    /// </summary>
    public static CheckCondition? Of(
        IndexModel index,
        EntityModel entity,
        IReadOnlyList<PropertyModel> members,
        NamingConvention convention,
        TargetDatabase database,
        List<DiagnosticInfo> diagnostics,
        string? alias = null
    )
    {
        if (index.Sql is { } sql)
        {
            return new SqlCondition(sql);
        }

        var condition = CheckDefinition.ConditionOfIndex(
            index,
            entity.Name,
            members,
            convention,
            database,
            diagnostics,
            alias,
            entity
        );

        return condition is null ? null : new ExpressionCondition(condition);
    }

    /// <summary>Its text: two conditions with one text are the same.</summary>
    public static string Written(CheckCondition condition) =>
        PostgreSqlRenderer.Instance.IndexCondition(condition);
}
