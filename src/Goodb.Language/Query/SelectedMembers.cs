using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>The members of the record a projection or a <c>returning</c> list is read into.</summary>
internal static class SelectedMembers
{
    /// <summary>A member of a <c>select</c>, which takes another name before <c>=</c>.</summary>
    public static DeclaredMember Selected(string name, LocationInfo? location) =>
        new(name, Naming.ToPascalCase(name), location, "write another name before '='")
        {
            AdviceWhenRepeated = "list it once, or write another name before '='",
        };

    /// <summary>A reference or a collection with a shape of its own, which takes no <c>=</c>.</summary>
    public static DeclaredMember Shaped(string name, LocationInfo? location) =>
        new(name, Naming.ToPascalCase(name), location, "rename the query")
        {
            AdviceWhenRepeated = "select it once",
        };

    /// <summary>A member that a query lists of <paramref name="row"/>.</summary>
    public static DeclaredMember Listed(SelectedMember member, CatalogEntity row) =>
        Selected(member.Name, member.Location) with
        {
            IsOfAnEntity = !row.IsOfQueries,
        };

    /// <summary>A member that a mutation returns.</summary>
    /// <param name="member">The member.</param>
    /// <param name="entity">The entity that the mutation writes.</param>
    /// <param name="alias">The alias of its row.</param>
    public static DeclaredMember Returned(SelectedMember member, string entity, string alias)
    {
        var named =
            $"write another name before '=', as '{NamingConventions.Resolve(entity, null, NamingConvention.SnakeCase)}_{member.Name} = {member.ValueOf(alias)}'";

        return new(member.Name, Naming.ToPascalCase(member.Name), member.Location, named)
        {
            IsOfAnEntity = !member.IsNamed,
            AdviceWhenRepeated = $"list it once, or {named}",
        };
    }
}
