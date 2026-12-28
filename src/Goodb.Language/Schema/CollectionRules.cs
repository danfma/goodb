using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What a <c>List</c> needs to have an order and a <c>Map</c> to have a key (030), a <c>Set</c> to tell its elements
/// apart, and any collection to name its owner (034). A <c>Bag</c> needs nothing else.
/// </summary>
internal static class CollectionRules
{
    /// <summary>
    /// Every problem of the collections that <paramref name="entities"/> declare or inherit, each once, over the
    /// entities that they reach.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> Problems(
        IReadOnlyList<EntityModel> entities,
        IReadOnlyList<EntityModel> reachable,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        var elements = reachable.Where(x => !x.IsTemplate).ToList();

        return entities
            .SelectMany(x => Of(x, elements, targets, convention))
            .Concat(ListPositionRules.UnfillableLists(entities, reachable))
            .Distinct();
    }

    /// <summary>
    /// Whether a statement can read the collection, which one over a refused declaration cannot: its problem is
    /// already reported with the schema.
    /// </summary>
    /// <param name="collection">The collection.</param>
    /// <param name="element">The entity of its elements.</param>
    /// <param name="hasTarget">Whether a reference of the element points to an entity.</param>
    /// <param name="columnsOf">The columns resolved for a reference of the element.</param>
    public static bool CanBeRead(
        ReferenceModel collection,
        EntityModel element,
        System.Func<ReferenceModel, bool> hasTarget,
        System.Func<ReferenceModel, IReadOnlyList<ReferenceColumn>> columnsOf
    ) =>
        // The table of a collection has the order, the key and the reference to the owner that it needs.
        collection.Place == CollectionStorage.Table
        || collection.Kind switch
        {
            _ when ValueMemberProblem(collection, element) is not null => false,
            // A set of values tells itself apart, and needs no key of the element.
            ReferenceKind.Set when collection.Storage is not null => true,
            // The key of the element ends the order, so it has to be one that can be written.
            ReferenceKind.List => collection.ReadingOrder is not null
                && !ListProblems(collection, element, columnsOf).Any()
                && EntityColumns
                    .KeyMemberNames(element)
                    .All(name => IsColumn(name, element, hasTarget)),
            ReferenceKind.Map => collection.Key is not null
                && !KeyProblems(collection, element).Any(),
            ReferenceKind.Set => collection.Key is null
                ? !collection.IsOptionRefused
                    && EntityColumns.KeyMemberNames(element).Count > 0
                    && EntityColumns
                        .KeyMemberNames(element)
                        .All(name => IsColumn(name, element, hasTarget))
                : !KeyProblems(collection, element).Any(),
            _ => true,
        };

    private static bool IsColumn(
        string name,
        EntityModel element,
        System.Func<ReferenceModel, bool> hasTarget
    ) =>
        element.Properties.Any(x => x.Name == name)
        || EntityColumns.ToOne(element).Any(x => x.Name == name && hasTarget(x));

    private static IEnumerable<DiagnosticInfo> Of(
        EntityModel owner,
        IReadOnlyList<EntityModel> elements,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        foreach (var collection in owner.References)
        {
            // A target that is not an entity with a table is reported as such.
            if (elements.FirstOrDefault(collection.Means) is not { } element)
            {
                continue;
            }

            // What an abstract entity declares is judged in each entity that inherits it.
            if (!owner.IsTemplate && OwnerProblem(collection, owner, element) is { } unowned)
            {
                yield return unowned;
            }

            if (ValueMemberProblem(collection, element) is { } unreadable)
            {
                yield return unreadable;
            }

            if (collection.Kind == ReferenceKind.List)
            {
                var columnsOf = targets.LookupFor(element, convention);

                foreach (var problem in ListProblems(collection, element, columnsOf))
                {
                    yield return problem;
                }
            }
            else if (collection is { Kind: ReferenceKind.Set, Key: null, Storage: null })
            {
                if (WithoutKey(collection, element) is { } keyless)
                {
                    yield return keyless;
                }
            }
            else if (collection.Kind == ReferenceKind.Map || collection.Key is not null)
            {
                var problems = KeyProblems(collection, element).ToList();

                foreach (var problem in problems)
                {
                    yield return problem;
                }

                if (
                    problems.Count == 0
                    && SharedKey(collection, owner, element, targets, convention) is { } shared
                )
                {
                    yield return shared;
                }
            }
        }
    }

    /// <summary>Whether a member may hold the values of a collection of <paramref name="type"/> (047).</summary>
    public static bool CanBeValue(PropertyModel member, string type) =>
        !member.IsNullable && member.DslType == type;

    // What 'value:' names has to be a member that every element has, of the type of the values.
    private static DiagnosticInfo? ValueMemberProblem(
        ReferenceModel collection,
        EntityModel element
    )
    {
        if (collection.Storage is not EntityMemberStorage values)
        {
            return null;
        }

        var problem = element.Properties.FirstOrDefault(x => x.Name == values.Member) switch
        {
            null => MissingMemberProblem(values.Member, element),
            { IsNullable: true } =>
                $"'{values.Member}' is optional, and a collection holds no null",
            var member when !CanBeValue(member, values.ElementType) =>
                $"'{values.Member}' is a {member.TypeName}, and the values are {values.ElementType}",
            _ => null,
        };

        return problem is null
            ? null
            : Report(
                DiagnosticDescriptors.UnusableValueMember,
                values.Location,
                collection.Name,
                values.Member,
                problem
            );
    }

    private static DiagnosticInfo? OwnerProblem(
        ReferenceModel collection,
        EntityModel owner,
        EntityModel element
    )
    {
        if (collection.Owner is not { } named || Backlinks.Of(element, owner, collection).Count > 0)
        {
            return null;
        }

        var references = Backlinks.All(element, owner).Select(x => x.Name).ToList();

        return Report(
            DiagnosticDescriptors.OwnerThatIsNoBacklink,
            named.Location,
            collection.Name,
            named.Member,
            element.Name,
            owner.Name,
            references.Count == 0 ? "it has none" : "it has " + string.Join(", ", references)
        );
    }

    private static IEnumerable<DiagnosticInfo> ListProblems(
        ReferenceModel collection,
        EntityModel element,
        System.Func<ReferenceModel, IReadOnlyList<ReferenceColumn>> columnsOf
    )
    {
        foreach (var problem in ListPositionRules.Problems(collection, element, columnsOf))
        {
            yield return problem;
        }

        if (collection.ReadingOrder is null)
        {
            // One that was written and refused is reported once, not as missing too.
            if (collection.IsOptionRefused)
            {
                yield break;
            }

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

        // The member of 'index:' has its own rules, and an 'order:' beside it is refused whole.
        if (collection.Index is not null || collection.Order is not { } order)
        {
            yield break;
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

        return type.CanOrderList
            ? null
            : $"'{name}' is a {member.TypeName}, which has no order here";
    }

    private static string MissingMemberProblem(string name, EntityModel element) =>
        element.References.Any(x => x.Name == name)
            ? $"'{name}' is a reference; name a value member of '{element.Name}'"
            : $"'{element.Name}' has no member '{name}'";

    private static DiagnosticInfo? WithoutKey(ReferenceModel set, EntityModel element) =>
        set.IsOptionRefused || EntityColumns.KeyMemberNames(element).Count > 0
            ? null
            : Report(
                DiagnosticDescriptors.SetOfElementWithoutKey,
                set.NameLocation,
                set.Name,
                element.Name
            );

    // Of a Map, or of a Set that says 'key:'.
    private static IEnumerable<DiagnosticInfo> KeyProblems(
        ReferenceModel collection,
        EntityModel element
    )
    {
        // What a key of several declarations may be has been said of it (ORM043).
        if (collection.IsAmbiguous)
        {
            yield break;
        }

        if (collection.KeyType is { } declared && !CanBeKey(declared))
        {
            yield return UnusableType(collection, declared);

            yield break;
        }

        if (collection.Key is not { } key)
        {
            if (collection.IsOptionRefused)
            {
                yield break;
            }

            yield return Report(
                collection.Storage is null
                    ? DiagnosticDescriptors.MapWithoutKey
                    : DiagnosticDescriptors.MapOfValuesWithoutKey,
                collection.NameLocation,
                collection.Name,
                element.Name,
                collection.KeyType!
            );

            yield break;
        }

        var member = element.Properties.FirstOrDefault(x => x.Name == key.Member);

        // A Set has no type of its own for the key, so the member's has to be one.
        if (collection.KeyType is null && member is not null && !CanBeKey(member.DslType))
        {
            yield return UnusableType(collection, member.DslType);

            yield break;
        }

        if (KeyMemberProblem(key.Member, collection.KeyType, element) is { } problem)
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

    /// <summary>Whether the member of a type can key the entities of a <c>Set</c> or a <c>Map</c>.</summary>
    public static bool CanBeKey(string dslType) =>
        TypeMap.TryMap(dslType, out _) && GoodbType.From(dslType).CanIdentify;

    private static DiagnosticInfo UnusableType(ReferenceModel collection, string dslType) =>
        Report(
            DiagnosticDescriptors.UnusableKeyType,
            collection.NameLocation,
            collection.Name,
            dslType
        );

    private static string? KeyMemberProblem(string name, string? keyType, EntityModel element)
    {
        if (element.Properties.FirstOrDefault(x => x.Name == name) is not { } member)
        {
            return MissingMemberProblem(name, element);
        }

        if (member.IsNullable)
        {
            return $"'{name}' is optional, and every element needs its key";
        }

        return keyType is null || member.DslType == keyType
            ? null
            : $"'{name}' is a {member.TypeName}, and the keys are {keyType}";
    }

    // Two elements of one owner cannot have one key when the columns of a unique set of the element are among those of
    // the key and of the reference to the owner. Without exactly one such reference the collection cannot be read, which a query reports.
    private static DiagnosticInfo? SharedKey(
        ReferenceModel collection,
        EntityModel owner,
        EntityModel element,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        var backlinks = Backlinks.Of(element, owner, collection);

        // Without a key there is nothing to share, and that is already reported.
        if (backlinks.Count != 1 || collection.Key is not { Member: var member })
        {
            return null;
        }

        var reference = backlinks[0].Name;

        var columnsByMember = EntityColumns.ColumnsByMember(
            element,
            x => targets.ColumnsOf(element, x, convention),
            convention
        );

        var ofOwnerAndKey = Columns([member, reference]);

        var isUnique = UniqueKeys
            .Of(element)
            .Any(key => Columns(key)?.IsSubsetOf(ofOwnerAndKey!) == true);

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

        HashSet<string>? Columns(IEnumerable<string> members) =>
            UniqueKeys.Columns(
                members,
                x => columnsByMember.TryGetValue(x, out var columns) ? columns : null
            );
    }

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
