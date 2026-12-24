using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>A to-one reference followed on the way to a member.</summary>
internal sealed record NavigationHop(ReferenceModel Reference, EntityModel Target, string Schema);

/// <summary>Why a path leads nowhere: <paramref name="Segment"/> of <paramref name="Owner"/> is not what it needs to be.</summary>
internal sealed record NavigationFailure(int Segment, EntityModel Owner, ReferenceKind? Reference);

/// <summary>
/// The to-one references and the value member that a dotted path such as <c>writer.name</c> names, from an entity.
/// Every place that reads such a path resolves it here.
/// </summary>
internal sealed record NavigationPath(
    IReadOnlyList<NavigationHop> Hops,
    EntityModel Owner,
    PropertyModel Member
)
{
    /// <summary>Whether an absent reference on the way leaves the member without a value.</summary>
    public bool MayBeAbsent => Hops.Any(x => !x.Reference.IsRequired);

    /// <summary>
    /// Resolves <paramref name="names"/> from <paramref name="root"/>. Returns <see langword="null"/> and the first
    /// segment that does not resolve.
    /// </summary>
    public static NavigationPath? Resolve(
        EntityModel root,
        IReadOnlyList<string> names,
        IReadOnlyDictionary<string, (EntityModel Entity, string Schema)> entities,
        out NavigationFailure? failure
    )
    {
        failure = null;
        var owner = root;
        var hops = new List<NavigationHop>();

        for (var i = 0; i < names.Count - 1; i++)
        {
            var reference = owner.References.FirstOrDefault(x => x.Name == names[i]);

            if (
                reference is not { Kind: ReferenceKind.Ref }
                || !entities.TryGetValue(reference.TargetEntity, out var target)
            )
            {
                failure = new NavigationFailure(i, owner, reference?.Kind);
                return null;
            }

            hops.Add(new NavigationHop(reference, target.Entity, target.Schema));
            owner = target.Entity;
        }

        var last = names[names.Count - 1];
        var member = owner.Properties.FirstOrDefault(x => x.Name == last);

        if (member is null)
        {
            var reference = owner.References.FirstOrDefault(x => x.Name == last);
            failure = new NavigationFailure(names.Count - 1, owner, reference?.Kind);
            return null;
        }

        return new NavigationPath(hops, owner, member);
    }
}
