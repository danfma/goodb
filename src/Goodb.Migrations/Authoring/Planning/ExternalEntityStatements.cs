using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Planning.Blocking;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// An entity that a statement declares whole, with the word the statement starts with, the indexes that are written in
/// front of it and those that are added after it.
/// </summary>
internal sealed record DeclaredWhole(
    string Verb,
    EntityShape Entity,
    IReadOnlyList<IndexModel> Indexes,
    IReadOnlyList<IndexModel> IndexesAfter
)
{
    /// <summary>The members that the database computes (116) and what names them, which are written after it too.</summary>
    public IReadOnlyList<ChangeLine> ComputedAfter { get; init; } = [];
}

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
                .Select(x => new DeclaredWhole(External, x, x.Model.Indexes, [])),
            .. match
                .Pairs.Where(x =>
                    x.IsDeclaredWhole
                    && !blockage.Holds(x.QualifiedName)
                    && (x.IsRestored || IsAnotherDeclaration(x))
                )
                .Select(Declaring),
        ];

    private static DeclaredWhole Declaring(EntityPair pair)
    {
        if (pair.Target.Model.IsExternal)
        {
            return new DeclaredWhole(External, pair.Target, pair.Target.Model.Indexes, []);
        }

        var written = AdoptedComputedMembers.Without(pair);

        return new DeclaredWhole(
            Adopt,
            written.Target,
            AdoptedIndexes.StatedBy(written),
            AdoptedIndexes.AddedBy(written)
        )
        {
            ComputedAfter = AdoptedComputedMembers.LinesOf(pair),
        };
    }

    private static bool IsAnotherDeclaration(EntityPair pair)
    {
        var (source, target) = (pair.Source, pair.Target);

        return source.Model.IsExternal != target.Model.IsExternal
            || !source.HasTableOf(target)
            || source.Indexes.Count != target.Indexes.Count
            || !source.Indexes.All(x => target.Indexes.Any(x.IsSameAs))
            || !ByName(source).SequenceEqual(ByName(target))
            || source.Constraints.Count != target.Constraints.Count
            || !source.Constraints.All(x => target.Constraints.Any(x.IsSameAs));
    }

    private static IEnumerable<MemberShape> ByName(EntityShape entity) =>
        entity.Members.OrderBy(x => x.Name, System.StringComparer.Ordinal);
}
