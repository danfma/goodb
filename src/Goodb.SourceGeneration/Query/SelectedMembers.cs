using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Query;

/// <summary>The members of the record a projection or a <c>returning</c> list is read into.</summary>
internal static class SelectedMembers
{
    public static DeclaredMember Declared(SelectedMember member, string unit) =>
        new(
            member.Name,
            Naming.ToPascalCase(member.Name),
            member.Location,
            $"list it once, or rename {unit}"
        );
}
