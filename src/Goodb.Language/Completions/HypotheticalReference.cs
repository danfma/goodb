using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>
/// An entity as it would be with a reference that is being written, so that the rules of the keys say whether it may be.
/// </summary>
internal static class HypotheticalReference
{
    /// <summary>The entity with the reference in the place of the member of its name.</summary>
    public static CatalogEntity Added(
        CatalogEntity owner,
        string name,
        string target,
        IReadOnlyList<ReferenceByPart> keyParts,
        bool isRequired = true
    )
    {
        var location = owner.Model.NameLocation!;

        var reference = new ReferenceModel(
            name,
            target,
            ReferenceKind.Ref,
            KeyType: null,
            IsRequired: isRequired,
            location,
            NameLocation: location
        )
        {
            KeyParts = new EquatableArray<ReferenceByPart>([.. keyParts]),
        };

        return owner with
        {
            Model = owner.Model with
            {
                Properties = new EquatableArray<PropertyModel>([
                    .. owner.Model.Properties.Where(x => x.Name != name),
                ]),
                References = new EquatableArray<ReferenceModel>([
                    .. owner.Model.References.Where(x => x.Name != name),
                    reference,
                ]),
            },
        };
    }

    /// <summary>What a reference reaches, where this entity stands for the one of its name.</summary>
    public static CatalogEntity? Reached(
        this CatalogEntity hypothetical,
        EntityCatalog catalog,
        CatalogEntity from,
        ReferenceModel reference
    ) =>
        catalog.Target(from, reference) is not { } found ? null
        : found.Model.Name == hypothetical.Model.Name && found.Module == hypothetical.Module
            ? hypothetical
        : found;
}
