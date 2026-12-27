using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Planning.Blocking;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>An entity that a statement declares whole, with the word the statement starts with.</summary>
internal sealed record DeclaredWhole(string Verb, EntityShape Entity);

/// <summary>
/// What <c>create</c> writes of the entities that are external on either side (049). None of it touches the database,
/// so nothing of it is held to the rules of a change to a table.
/// </summary>
internal static class ExternalEntityStatements
{
    private const string External = "external";
    private const string Adopt = "adopt";

    public static bool Concerns(EntityPair pair) =>
        pair.Source.Model.IsExternal || pair.Target.Model.IsExternal;

    /// <summary>
    /// The entities that are declared anew: external ones that are new or changed, and those adopted. One that is blocked
    /// waits for what a person answers, as any other does.
    /// </summary>
    public static IReadOnlyList<DeclaredWhole> Of(SchemaMatch match, Blockage blockage) =>
        [
            .. match
                .NewEntities.Where(x => x.Model.IsExternal && !blockage.Holds(x.QualifiedName))
                .Select(x => new DeclaredWhole(External, x)),
            .. match
                .Pairs.Where(x =>
                    Concerns(x)
                    && !blockage.Holds(x.QualifiedName)
                    && (x.IsRestored || IsAnotherDeclaration(x))
                )
                .Select(x => new DeclaredWhole(
                    x.Target.Model.IsExternal ? External : Adopt,
                    x.Target
                )),
        ];

    private static bool IsAnotherDeclaration(EntityPair pair)
    {
        var (source, target) = (pair.Source, pair.Target);

        return source.Model.IsExternal != target.Model.IsExternal
            || !source.HasTableOf(target)
            || !ByName(source).SequenceEqual(ByName(target))
            || source.Constraints.Count != target.Constraints.Count
            || !source.Constraints.All(x => target.Constraints.Any(x.IsSameAs));
    }

    private static IEnumerable<MemberShape> ByName(EntityShape entity) =>
        entity.Members.OrderBy(x => x.Name, System.StringComparer.Ordinal);
}
