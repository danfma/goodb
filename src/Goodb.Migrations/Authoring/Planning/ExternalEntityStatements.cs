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
/// so that only what says which entity is which, and in what order, keeps one from being written.
/// </summary>
internal static class ExternalEntityStatements
{
    /// <summary>The word that takes a table of another owner for one of the project.</summary>
    public const string Adopt = "adopt";

    private const string External = "external";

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
                    x.IsDeclaredWhole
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
