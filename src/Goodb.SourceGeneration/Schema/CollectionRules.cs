using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Microsoft.CodeAnalysis;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What a <c>List</c> needs to have an order and a <c>Map</c> to have a key (030). The other collections need
/// nothing here.
/// </summary>
internal static class CollectionRules
{
    /// <summary>Every problem of the collections that these entities declare or inherit, each once.</summary>
    public static IEnumerable<DiagnosticInfo> Problems(IReadOnlyList<EntityModel> entities)
    {
        var elements = entities
            .Where(x => !x.IsAbstract)
            .GroupBy(x => x.Name, System.StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.First(), System.StringComparer.Ordinal);

        return entities.SelectMany(x => Of(x, elements)).Distinct();
    }

    /// <summary>
    /// Whether a statement can read the collection, which one over a refused declaration cannot: its problem is
    /// already reported with the schema.
    /// </summary>
    public static bool CanBeRead(ReferenceModel collection, EntityModel element) =>
        collection.Kind switch
        {
            ReferenceKind.List => !OrderProblems(collection, element).Any(),
            ReferenceKind.Map => !KeyProblems(collection, element).Any()
                && collection.Key!.Member.Length > 0,
            _ => true,
        };

    private static IEnumerable<DiagnosticInfo> Of(
        EntityModel owner,
        Dictionary<string, EntityModel> elements
    )
    {
        foreach (var collection in owner.References)
        {
            // A target that is not an entity with a table is reported as such.
            if (!elements.TryGetValue(collection.TargetEntity, out var element))
            {
                continue;
            }

            if (collection.Kind == ReferenceKind.List)
            {
                foreach (var problem in OrderProblems(collection, element))
                {
                    yield return problem;
                }
            }
            else if (collection.Kind == ReferenceKind.Map)
            {
                var problems = KeyProblems(collection, element).ToList();

                foreach (var problem in problems)
                {
                    yield return problem;
                }

                if (problems.Count == 0 && SharedKey(collection, owner, element) is { } shared)
                {
                    yield return shared;
                }
            }
        }
    }

    private static IEnumerable<DiagnosticInfo> OrderProblems(
        ReferenceModel collection,
        EntityModel element
    )
    {
        if (collection.Order is not { } order)
        {
            yield return Report(
                DiagnosticDescriptors.ListWithoutOrder,
                collection.NameLocation,
                collection.Name,
                element.Name,
                ExampleMember(element)
            );

            yield break;
        }

        if (EntityColumns.KeyMemberNames(element).Count == 0)
        {
            yield return Report(
                DiagnosticDescriptors.ListOfElementWithoutKey,
                collection.NameLocation,
                collection.Name,
                element.Name
            );
        }

        var named = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (var member in order.Members)
        {
            var problem = named.Add(member.Name)
                ? UnorderableProblem(member.Name, element)
                : $"'{member.Name}' is named more than once";

            if (problem is not null)
            {
                yield return Report(
                    DiagnosticDescriptors.UnorderableMember,
                    order.Location,
                    collection.Name,
                    member.Name,
                    problem
                );
            }
        }
    }

    private static string? UnorderableProblem(string name, EntityModel element)
    {
        if (element.Properties.FirstOrDefault(x => x.Name == name) is not { } member)
        {
            return MissingMemberProblem(name, element);
        }

        var type = GoodbType.From(member.DslType);

        return type.IsSortable && type != GoodbType.Bool
            ? null
            : $"'{name}' is a {type.Name}, which has no order here";
    }

    private static string MissingMemberProblem(string name, EntityModel element) =>
        element.References.Any(x => x.Name == name)
            ? $"'{name}' is a reference; name a value member of '{element.Name}'"
            : $"'{element.Name}' has no member '{name}'";

    private static IEnumerable<DiagnosticInfo> KeyProblems(
        ReferenceModel collection,
        EntityModel element
    )
    {
        var keyType = collection.KeyType!;

        if (!TypeMap.TryMap(keyType, out _) || !GoodbType.From(keyType).CanIdentify)
        {
            yield return Report(
                DiagnosticDescriptors.UnusableKeyType,
                collection.NameLocation,
                collection.Name,
                keyType
            );

            yield break;
        }

        if (collection.Key is not { } key)
        {
            yield return Report(
                DiagnosticDescriptors.MapWithoutKey,
                collection.NameLocation,
                collection.Name,
                element.Name,
                keyType
            );

            yield break;
        }

        // A refused '@key' names no member.
        if (key.Member.Length > 0 && KeyMemberProblem(key.Member, keyType, element) is { } problem)
        {
            yield return Report(
                DiagnosticDescriptors.UnusableKeyMember,
                key.Location,
                collection.Name,
                key.Member,
                problem
            );
        }
    }

    private static string? KeyMemberProblem(string name, string keyType, EntityModel element)
    {
        if (element.Properties.FirstOrDefault(x => x.Name == name) is not { } member)
        {
            return MissingMemberProblem(name, element);
        }

        if (member.IsNullable)
        {
            return $"'{name}' is optional, and every element needs its key";
        }

        return member.DslType == keyType
            ? null
            : $"'{name}' is a {member.DslType}, and the keys are {keyType}";
    }

    // Two elements of one owner cannot have one key when a unique set of the element is made of the key, the reference
    // to the owner, or both. Without exactly one such reference the collection cannot be read, which a query reports.
    private static DiagnosticInfo? SharedKey(
        ReferenceModel collection,
        EntityModel owner,
        EntityModel element
    )
    {
        var backlinks = Backlinks.Of(element, owner);
        var member = collection.Key!.Member;

        if (backlinks.Count != 1 || member.Length == 0)
        {
            return null;
        }

        var reference = backlinks[0].Name;
        var isUnique = UniqueSets(element).Any(set => set.All(x => x == member || x == reference));

        return isUnique
            ? null
            : Report(
                DiagnosticDescriptors.SharedMapKey,
                collection.NameLocation,
                collection.Name,
                member,
                reference,
                element.Name
            );
    }

    private static IEnumerable<IReadOnlyList<string>> UniqueSets(EntityModel element)
    {
        var members = element
            .Properties.Where(x => x.Constraints.Any(c => IsUnique(c.Kind)))
            .Select(x => (IReadOnlyList<string>)[x.Name]);

        var declared = element
            .Constraints.Where(x => IsUnique(x.Kind) && x.Targets.Count > 0)
            .Select(x => (IReadOnlyList<string>)[.. x.Targets]);

        return members.Concat(declared);
    }

    private static bool IsUnique(ConstraintKind kind) =>
        kind is ConstraintKind.Primary or ConstraintKind.Unique;

    // What the message of a List without an order shows: the key, which always orders, or else some member.
    private static string ExampleMember(EntityModel element) =>
        EntityColumns.SingleKey(element)?.Name
        ?? element.Properties.FirstOrDefault(x => UnorderableProblem(x.Name, element) is null)?.Name
        ?? "member";

    private static DiagnosticInfo Report(
        DiagnosticDescriptor descriptor,
        LocationInfo? location,
        params string[] details
    ) => new(descriptor, location, new EquatableArray<string>(details));
}
