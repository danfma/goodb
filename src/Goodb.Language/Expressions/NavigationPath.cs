using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>A to-one reference followed on the way to a member.</summary>
internal sealed record NavigationHop(
    ReferenceModel Reference,
    EntityModel Target,
    string Schema,
    IReadOnlyList<ReferenceColumn> Columns
);

/// <summary>Why a path leads nowhere.</summary>
/// <param name="Segment">The index of the segment that does not resolve.</param>
/// <param name="Owner">The entity that the segment is a name of.</param>
/// <param name="Reference">The kind of reference the segment names, or null when it names none.</param>
/// <param name="Keyless">The target of the reference, when it has no key to be joined on.</param>
internal sealed record NavigationFailure(
    int Segment,
    EntityModel Owner,
    ReferenceKind? Reference,
    EntityModel? Keyless = null
);

/// <summary>
/// The to-one references and the value member that a dotted path such as <c>writer.name</c> names, from an entity.
/// Every place that reads such a path resolves it here.
/// </summary>
internal sealed record NavigationPath(
    IReadOnlyList<NavigationHop> Hops,
    CatalogEntity Owner,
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
        CatalogEntity root,
        IReadOnlyList<string> names,
        EntityCatalog entities,
        NamingConvention convention,
        out NavigationFailure? failure
    )
    {
        failure = null;
        var owner = root;
        var hops = new List<NavigationHop>();

        for (var i = 0; i < names.Count - 1; i++)
        {
            var reference = owner.Model.References.FirstOrDefault(x => x.Name == names[i]);

            if (
                reference is not { Kind: ReferenceKind.Ref }
                || entities.Target(owner, reference) is not { } target
            )
            {
                failure = new NavigationFailure(i, owner.Model, reference?.Kind);
                return null;
            }

            // Following a reference joins the target on its key, or on its explicit unique key.
            if (!reference.HasExplicitKey && !EntityColumns.HasIdentity(target.Model))
            {
                failure = new NavigationFailure(i, owner.Model, reference.Kind, target.Model);
                return null;
            }

            hops.Add(
                new NavigationHop(
                    reference,
                    target.Model,
                    target.DefaultSchema,
                    entities.ColumnsOf(owner, reference, convention)
                )
            );

            owner = target;
        }

        var last = names[names.Count - 1];
        var member = owner.Model.Properties.FirstOrDefault(x => x.Name == last);

        if (member is null)
        {
            var reference = owner.Model.References.FirstOrDefault(x => x.Name == last);
            failure = new NavigationFailure(names.Count - 1, owner.Model, reference?.Kind);
            return null;
        }

        return new NavigationPath(hops, owner, member);
    }
}
