using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Writing;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The members of an entity that the database computes (116), where their columns cannot just be altered with the others: no
/// row loses anything with one, so it goes before what it is computed from changes, and comes back after that.
/// </summary>
/// <param name="Early">Those that go before anything else of the migration touches what they are computed from.</param>
/// <param name="Leaving">Those that go in the block of the entity.</param>
/// <param name="Late">Those that come once the rows that exist are filled.</param>
/// <param name="OverValues">
/// Those of the project whose name a column with written values has, live or kept aside: only a person lets go of these.
/// </param>
internal sealed record ComputedMembers(
    IReadOnlyList<string> Early,
    IReadOnlyList<string> Leaving,
    IReadOnlyList<string> Late,
    IReadOnlyList<string> OverValues
)
{
    /// <param name="pair">The entity.</param>
    /// <param name="changesEarly">Whether a member changes or goes before the block of the entity.</param>
    /// <param name="isFilledLater">Whether a member is as the project declares it only after a fill.</param>
    public static ComputedMembers Of(
        EntityPair pair,
        Func<string, bool> changesEarly,
        Func<string, bool> isFilledLater
    )
    {
        var late = pair
            .Target.Members.Where(x =>
                pair.Target.IsComputedFrom(x, isFilledLater) && pair.Source.Member(x.Name) != x
            )
            .Select(x => x.Name)
            .ToList();

        var early = pair
            .Source.Members.Where(x => pair.Source.IsComputedFrom(x, changesEarly))
            .Select(x => x.Name)
            .ToList();

        var leaving = pair
            .Source.Members.Where(x =>
                x.IsComputed
                && !early.Contains(x.Name)
                && (pair.Target.Member(x.Name) is not { IsComputed: true } || late.Contains(x.Name))
            )
            .Select(x => x.Name)
            .ToList();

        var overValues = pair
            .Target.Members.Where(x =>
                x.IsComputed
                && (
                    pair.Source.Member(x.Name) is { IsComputed: false }
                    || pair.KeptColumn(x.Name) is not null
                )
            )
            .Select(x => x.Name)
            .ToList();

        return new ComputedMembers(early, leaving, late, overValues);
    }

    /// <summary>
    /// The entity for the rest of the plan: as it is once those that go are gone, and without those that wait for a person.
    /// </summary>
    public EntityPair Without(EntityPair pair) =>
        pair with
        {
            Source = pair.Source.Without([.. Early, .. Leaving, .. OverValues]),
            Target = pair.Target.Without(OverValues),
        };

    /// <summary>What a person decides of one that takes the name of a column with values.</summary>
    public static IReadOnlyList<string> DecisionOn(EntityPair pair, string member)
    {
        var text = DeclarationText.Member(pair.Target.Model, member);
        var written = string.Join(" ", text.Annotations.Prepend(text.Signature));

        return
        [
            $"{pair.Name}.{member} is computed by the database now, and its column has values that were written. Once they are",
            $"not needed, write `alter entity {pair.Name} {{ drop {member}; add {written} }}`, which destroys them: apply then",
            "needs --allow-destructive. An index over the member goes with the column, and the next `create` writes it again.",
        ];
    }
}
