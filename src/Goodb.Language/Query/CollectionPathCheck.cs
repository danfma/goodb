using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// What is wrong with a path itself, where an aggregate function takes a collection and the path is none (087). It is said
/// before that, and in one order.
/// </summary>
internal sealed class CollectionPathCheck(UnitScope scope, PlanningContext context)
{
    /// <summary>
    /// Whether a name of <paramref name="path"/> is not in scope after a <c>group</c>, is read with the wrong one of
    /// <c>.</c> and <c>?.</c>, or is no member, which is then reported.
    /// </summary>
    public bool Refuses(EquatableArray<NameSegment> path)
    {
        if (scope.ReportIfPreGroup(path[0], path.Count > 1 ? path[1] : null))
        {
            return true;
        }

        return scope.Row(path[0].Text) is { } row
            && (!scope.CheckConditionalAccess(path, row) || ReportUnknownSegment(row.Entity, path));
    }

    // Walks reference hops so an unknown member at any depth reports ORM011 rather than ORM610.
    private bool ReportUnknownSegment(CatalogEntity entity, EquatableArray<NameSegment> segments)
    {
        var current = entity;

        for (var i = 1; i < segments.Count; i++)
        {
            var segment = segments[i];
            var isLast = i == segments.Count - 1;

            if (
                current.Model.References.FirstOrDefault(x => x.Name == segment.Text) is
                { } reference
            )
            {
                if (
                    isLast
                    || reference.Kind != ReferenceKind.Ref
                    || context.Entities.Target(current, reference) is not { } next
                )
                {
                    return false;
                }

                current = next;
                continue;
            }

            if (current.Model.Properties.Any(x => x.Name == segment.Text))
            {
                return false;
            }

            context.Report(
                DiagnosticDescriptors.UnknownQueryColumn,
                segment.Location,
                segment.Text,
                current.Model.Name
            );

            return true;
        }

        return false;
    }
}
