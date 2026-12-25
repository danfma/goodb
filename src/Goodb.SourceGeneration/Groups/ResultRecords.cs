using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Groups;

/// <summary>
/// The names of the records a unit is given, from what it says alone: the result of a select or a <c>returning</c>,
/// and one for each reference a shape follows.
/// </summary>
internal static class ResultRecords
{
    public static IEnumerable<string> Of(QueryModel query)
    {
        var result = GroupName.ResultTypeName(query.Group, Naming.ToPascalCase(query.Name));

        if (query.IsShaped)
        {
            return new[] { result }.Concat(Nested(result, query.Shape!.Nodes));
        }

        var isRecord = query.IsComposed ? query.IntoType is null : query.IsProjection;

        return isRecord ? [result] : [];
    }

    public static IEnumerable<string> Of(CommandModel command) =>
        command.Returning?.Kind == ReturningKind.Projection
            ? [GroupName.ResultTypeName(command.Group, Naming.ToPascalCase(command.Name))]
            : [];

    // A member selected twice is reported as such, and is one record here.
    private static IEnumerable<string> Nested(string parent, EquatableArray<ShapeNode> nodes) =>
        nodes
            .Where(x => x.IsRef && x.Member.Count == 0)
            .GroupBy(x => Naming.ToPascalCase(x.Name), System.StringComparer.Ordinal)
            .SelectMany(x =>
            {
                var type = GroupName.NestedTypeName(parent, x.Key);

                return new[] { type }.Concat(Nested(type, x.First().Children));
            });
}
