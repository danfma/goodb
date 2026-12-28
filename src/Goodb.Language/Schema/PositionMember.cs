using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>Which members can keep the position of an element in a list (034).</summary>
internal static class PositionMember
{
    /// <summary>Whether the member of <paramref name="element"/> of this name can.</summary>
    public static bool CanKeep(
        string name,
        EntityModel element,
        Func<ReferenceModel, IReadOnlyList<ReferenceColumn>>? columnsOf = null
    ) => Problem(name, element, columnsOf) is null;

    /// <summary>Why it cannot, or null when it can.</summary>
    public static string? Problem(
        string name,
        EntityModel element,
        Func<ReferenceModel, IReadOnlyList<ReferenceColumn>>? columnsOf = null
    )
    {
        if (element.Properties.FirstOrDefault(x => x.Name == name) is not { } member)
        {
            return element.References.Any(x => x.Name == name)
                ? $"'{name}' is a reference; name a value member of '{element.Name}'"
                : $"'{element.Name}' has no member '{name}'; declare it, as a Short, an Int or a Long";
        }

        if (member.DslType is not ("Short" or "Int" or "Long"))
        {
            return $"'{name}' is a {member.TypeName}, and a position is a Short, an Int or a Long";
        }

        if (member.IsNullable)
        {
            return $"'{name}' is optional, and every element has a position";
        }

        if (member.Fill != MemberFill.None)
        {
            return $"'{name}' is already filled, by its {FillerOf(member)}";
        }

        return EntityColumns
            .KeyNames(element)
            .Any(x => EntityColumns.IsNamedBy(element, name, x, columnsOf))
            ? $"'{name}' is part of the primary key, which does not change"
            : null;
    }

    private static string FillerOf(PropertyModel member) =>
        member.Fill switch
        {
            MemberFill.Database => "'@generated'",
            MemberFill.Version => "'@concurrency'",
            _ => "'@default'",
        };
}
