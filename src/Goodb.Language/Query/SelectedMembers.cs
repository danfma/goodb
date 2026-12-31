using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>The members of the record a projection or a <c>returning</c> list is read into.</summary>
internal static class SelectedMembers
{
    /// <summary>A member that a unit lists of <paramref name="row"/>.</summary>
    public static DeclaredMember Declared(SelectedMember member, CatalogEntity row, string unit) =>
        new(
            member.Name,
            Naming.ToPascalCase(member.Name),
            member.Location,
            row.IsOfQueries ? "write another name before '='" : $"list it once, or rename {unit}"
        )
        {
            IsOfAnEntity = !row.IsOfQueries,
        };
}
