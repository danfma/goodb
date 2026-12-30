using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>
/// Completions inside <c>by (…)</c> on a reference (040, 086): target key parts, <c>shared</c>, <c>with</c>, and
/// compatible owner members.
/// </summary>
internal static class ReferenceKeyPartItems
{
    public static IEnumerable<Completion> Of(
        ExpectedReferenceKeyPart expected,
        CompletionSubject subject
    )
    {
        if (subject.Entities.Referred(subject.Module, expected.Target) is not { } referred)
        {
            return [];
        }

        var target = referred.SeenFrom(string.Empty);

        if (expected.Position == ReferenceKeyPartPosition.TargetPart)
        {
            return TargetParts(expected, target, subject);
        }

        // Parameters and records have no owner entity, so `shared` / `with` are never offered there (086).
        if (
            expected.Reference.Entity.Length == 0
            || subject.Entities.Referred(subject.Module, expected.Reference.Entity)
                is not { } holder
        )
        {
            return [];
        }

        var owner = holder.SeenFrom(string.Empty);

        return expected.Position switch
        {
            ReferenceKeyPartPosition.AfterPart => AfterPart(expected, owner, target, subject),
            ReferenceKeyPartPosition.AfterShared =>
            [
                new Completion("with", CompletionKind.Keyword),
            ],
            ReferenceKeyPartPosition.OwnerMember => OwnerMembers(expected, owner, target, subject),
            _ => [],
        };
    }

    // Target members belonging to the primary key or an unconditional 'unique' that still fits the parts written so far.
    private static IEnumerable<Completion> TargetParts(
        ExpectedReferenceKeyPart expected,
        CatalogEntity target,
        CompletionSubject subject
    )
    {
        var written = new HashSet<string>(
            expected.Written.Select(x => x.Part),
            StringComparer.Ordinal
        );

        var candidates = new HashSet<string>(
            UniqueKeys
                .Of(target.Model)
                .Where(key => written.All(w => key.Contains(w, StringComparer.Ordinal)))
                .SelectMany(key => key)
                .Where(name => !written.Contains(name)),
            StringComparer.Ordinal
        );

        if (candidates.Count == 0)
        {
            return [];
        }

        var memberItems = Items(target, subject).Where(x => candidates.Contains(x.Label)).ToList();

        var found = new HashSet<string>(memberItems.Select(x => x.Label), StringComparer.Ordinal);

        var dotted = candidates
            .Where(x => !found.Contains(x))
            .Select(x => new Completion(x, CompletionKind.Member));

        return memberItems.Concat(dotted);
    }

    private static IEnumerable<Completion> AfterPart(
        ExpectedReferenceKeyPart expected,
        CatalogEntity owner,
        CatalogEntity target,
        CompletionSubject subject
    ) =>
        expected.Part is { } part
        && MembersOf(owner.Model)
            .Where(x => x != expected.Reference.Name)
            .Any(member => CanHold(expected, owner, target, part, member, subject))
            ? [new Completion("shared", CompletionKind.Keyword)]
            : [];

    private static IEnumerable<Completion> OwnerMembers(
        ExpectedReferenceKeyPart expected,
        CatalogEntity owner,
        CatalogEntity target,
        CompletionSubject subject
    )
    {
        if (expected.Part is not { } chosen)
        {
            return [];
        }

        var holders = MembersOf(owner.Model).Where(x => x != expected.Reference.Name).ToList();

        return Items(owner, subject)
            .Where(x =>
                holders.Contains(x.Label)
                && CanHold(expected, owner, target, chosen, x.Label, subject)
            );
    }

    private static IEnumerable<Completion> Items(CatalogEntity entity, CompletionSubject subject) =>
        MemberItems.Properties(entity, subject).Concat(MemberItems.References(entity, subject));

    private static IEnumerable<string> MembersOf(EntityModel entity) =>
        entity
            .Properties.Select(x => x.Name)
            .Concat(entity.References.Where(x => x.Kind == ReferenceKind.Ref).Select(x => x.Name));

    // Checks whether `member` of `owner` is a valid holder for `part` of `target` beside the parts already written.
    private static bool CanHold(
        ExpectedReferenceKeyPart expected,
        CatalogEntity owner,
        CatalogEntity target,
        string part,
        string member,
        CompletionSubject subject
    )
    {
        if (!expected.IsOptional && IsOptionalMember(owner.Model, member))
        {
            return false;
        }

        var location = owner.Model.NameLocation!;

        var keyParts = new List<ReferenceByPart>(expected.Written.Where(x => x.Part != part))
        {
            new(part, member, location),
        };

        var referring = HypotheticalReference.Added(
            owner,
            expected.Reference.Name,
            expected.Target,
            keyParts,
            isRequired: !expected.IsOptional
        );

        var problem = KeyColumns.SharedProblemOf(
            referring,
            referring.Model.References.First(x => x.Name == expected.Reference.Name),
            target,
            x => x.Model,
            (from, reference) => referring.Reached(subject.Catalog, from, reference),
            subject.Entities.Settings.Naming
        );

        // NoUnique may clear once the remaining parts of the key are written; on an optional reference,
        // AllSharedOptionality may also clear once an own part or an optional shared part is added.
        return problem is null or { Kind: SharedProblemKind.NoUnique }
            || (expected.IsOptional && problem is { Kind: SharedProblemKind.AllSharedOptionality });
    }

    private static bool IsOptionalMember(EntityModel entity, string member) =>
        entity.Properties.Any(x => x.Name == member && x.IsNullable)
        || entity.References.Any(x => x.Name == member && !x.IsRequired);
}
