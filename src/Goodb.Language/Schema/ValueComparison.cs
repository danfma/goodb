using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>Says why a value type does not support what a unit does with it (ORM041).</summary>
internal static class ValueComparison
{
    /// <summary>
    /// Whether one type is an instant and the other a wall-clock time. Both are a <c>DateTime</c> in C#, so only the
    /// build can keep them apart.
    /// </summary>
    public static bool Mixes(string dslType, string otherDslType) =>
        (dslType, otherDslType) is ("DateTime", "LocalDateTime") or ("LocalDateTime", "DateTime");

    /// <summary>
    /// Reports a parameter of a unit that is filtered by or assigned to a member whose type it mixes with (ORM048).
    /// </summary>
    public static DiagnosticInfo? CheckParameter(
        string unitName,
        LocationInfo location,
        string memberName,
        string memberDslType,
        string memberTypeName,
        QueryParameter? parameter
    ) =>
        parameter is null || !Mixes(memberDslType, parameter.DslType)
            ? null
            : new(
                DiagnosticDescriptors.MixedDateTimeTypes,
                location,
                new EquatableArray<string>([
                    unitName,
                    memberTypeName,
                    memberName,
                    parameter.DslType,
                    parameter.Name,
                ])
            );

    /// <summary>Reports sorting by a value whose type has no order.</summary>
    public static DiagnosticInfo Unsortable(
        string unitName,
        LocationInfo location,
        string? member,
        GoodbType type
    ) => Report(unitName, location, member ?? "a value", type, "sorts by it");

    /// <summary>Reports a comparison that the type of its operands does not have.</summary>
    public static DiagnosticInfo Unsupported(
        string unitName,
        LocationInfo location,
        string? member,
        GoodbType type,
        ComparisonOperator comparison
    )
    {
        return Report(
            unitName,
            location,
            member ?? "a value",
            type,
            $"compares it with '{comparison.Symbol()}'"
        );
    }

    private static string AdviceFor(GoodbType type)
    {
        if (type.IsCollection)
        {
            return "a collection is searched with 'Contains', 'ContainsKey' and 'count(…)'";
        }

        if (type.IsBinary)
        {
            return "Bytes supports '==', '!=', 'in' and 'Length'";
        }

        return type.Name == "Json"
            ? "Json supports only '==' and '!='"
            : "declare it as Json if '==' and '!=' are enough";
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
            new EquatableArray<string>([member, type, unitName, use, AdviceFor(type)])
        );
}
