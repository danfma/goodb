using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>Says why a value type does not support what a unit does with it (ORM041).</summary>
internal static class ValueComparison
{
    /// <summary>Reports sorting by a member whose type has no order.</summary>
    public static DiagnosticInfo? CheckSort(string unitName, string filePath, PropertyModel member)
    {
        var type = GoodbType.From(member.DslType);

        return type.IsSortable
            ? null
            : Report(
                unitName,
                new LocationInfo(filePath, default, default),
                member.Name,
                type,
                "sorts by it"
            );
    }

    /// <summary>Reports a comparison that the type of its operands does not have.</summary>
    public static DiagnosticInfo Unsupported(
        string unitName,
        LocationInfo location,
        string? member,
        GoodbType type,
        ComparisonOperator comparison
    )
    {
        var written = comparison switch
        {
            ComparisonOperator.Equal => "==",
            ComparisonOperator.NotEqual => "!=",
            _ => SqlOperator.Of(comparison),
        };

        return Report(
            unitName,
            location,
            member ?? "a value",
            type,
            $"compares it with '{written}'"
        );
    }

    private static DiagnosticInfo Report(
        string unitName,
        LocationInfo location,
        string member,
        GoodbType type,
        string use
    ) =>
        new(
            DiagnosticDescriptors.UnsupportedComparison,
            location,
            new EquatableArray<string>([
                member,
                type,
                unitName,
                use,
                type.Name == "Json"
                    ? "Json supports only '==' and '!='"
                    : "declare it as Json if '==' and '!=' are enough",
            ])
        );
}
