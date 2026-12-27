using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>
/// The members that a reference may share with its owner (040): those of the pairs that the rules of the keys take.
/// </summary>
internal static class SharedPartItems
{
    public static IEnumerable<Completion> Of(ExpectedSharedPart expected, CompletionSubject subject)
    {
        if (
            subject.Entities.Referred(subject.Module, expected.Reference.Entity) is not { } holder
            || subject.Entities.Referred(subject.Module, expected.Target) is not { } referred
        )
        {
            return [];
        }

        var owner = holder.SeenFrom(string.Empty);
        var target = referred.SeenFrom(string.Empty);

        var holders = MembersOf(owner.Model).Where(x => x != expected.Reference.Name).ToList();

        bool IsHeld(string part, string member) =>
            IsTaken(expected, owner, target, part, member, subject);

        return expected.Part is { } chosen
            ? Items(owner, subject).Where(x => holders.Contains(x.Label) && IsHeld(chosen, x.Label))
            : Items(target, subject)
                .Where(x =>
                    expected.Written.All(w => w.Part != x.Label)
                    && holders.Any(member => IsHeld(x.Label, member))
                )
                .Select(x => x with { Written = x.Label + ": " });
    }

    private static IEnumerable<Completion> Items(CatalogEntity entity, CompletionSubject subject) =>
        MemberItems.Properties(entity, subject).Concat(MemberItems.References(entity, subject));

    private static IEnumerable<string> MembersOf(EntityModel entity) =>
        entity
            .Properties.Select(x => x.Name)
            .Concat(entity.References.Where(x => x.Kind == ReferenceKind.Ref).Select(x => x.Name));

    // The pair beside those written is one that the schema takes, once the target has the constraint over all of them.
    private static bool IsTaken(
        ExpectedSharedPart expected,
        CatalogEntity owner,
        CatalogEntity target,
        string part,
        string member,
        CompletionSubject subject
    )
    {
        List<SharedPart> pairs =
        [
            .. expected.Written.Where(x => x.Part != part),
            new SharedPart(part, member, owner.Model.NameLocation!),
        ];

        if (
            SharedTargets.WithUniqueOver(target.Model, [.. pairs.Select(x => x.Part)])
            is not { } constrained
        )
        {
            return false;
        }

        var referring = HypotheticalReference.Added(
            owner,
            expected.Reference.Name,
            expected.Target,
            pairs
        );

        return KeyColumns.SharedProblemOf(
            referring,
            referring.Model.References.First(x => x.Name == expected.Reference.Name),
            target with
            {
                Model = constrained,
            },
            x => x.Model,
            (from, reference) => referring.Reached(subject.Catalog, from, reference),
            subject.Entities.Settings.Naming
        )
            is null;
    }
}
