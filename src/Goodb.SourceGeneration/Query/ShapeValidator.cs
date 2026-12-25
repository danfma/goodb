using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using Microsoft.CodeAnalysis;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// Reports the shapes that <see cref="ShapePlanner"/> cannot plan: members that do not exist and collections whose
/// elements cannot be found.
/// </summary>
internal sealed class ShapeValidator(
    string queryName,
    string filePath,
    EntityCatalog entities,
    List<DiagnosticInfo> diagnostics
)
{
    /// <summary>Validates the shape of <paramref name="entity"/>; returns whether it can be planned.</summary>
    public bool Validate(EquatableArray<ShapeNode> nodes, CatalogEntity entity) =>
        Validate(nodes, entity, isElement: false);

    private bool Validate(EquatableArray<ShapeNode> nodes, CatalogEntity entity, bool isElement)
    {
        var isValid = true;
        var names = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (var node in nodes)
        {
            if (!names.Add(node.Name))
            {
                isValid = Report(DiagnosticDescriptors.DuplicateCompositionMember, node.Name);
                continue;
            }

            isValid &= node.IsRef
                ? ValidateReference(node, entity, isElement)
                : entity.Model.Properties.Any(x => x.Name == node.Name)
                    || ReportUnknown(node, entity.Model);
        }

        return isValid;
    }

    private bool ValidateReference(ShapeNode node, CatalogEntity entity, bool isElement)
    {
        var reference = entity.Model.References.FirstOrDefault(x => x.Name == node.Name);

        if (reference is null || entities.Target(entity, reference) is not { } target)
        {
            return ReportUnknown(node, entity.Model);
        }

        if (reference.Kind == ReferenceKind.Ref)
        {
            return EntityColumns.SingleKey(target.Model) is null
                ? ReportMissingKey(node, target.Model)
                : Validate(node.Children, target, isElement);
        }

        if (isElement)
        {
            return Report(DiagnosticDescriptors.NestedShapeCollection, node.Name);
        }

        // The elements refer to their owner by its key.
        if (EntityColumns.SingleKey(entity.Model) is null)
        {
            return ReportMissingKey(node, entity.Model);
        }

        var backlinks = Backlinks.Of(target.Model, entity.Model);

        return backlinks.Count switch
        {
            0 => Report(
                DiagnosticDescriptors.CollectionWithoutBacklink,
                node.Name,
                target.Model.Name,
                entity.Model.Name
            ),
            1 => Validate(node.Children, target, isElement: true),
            _ => Report(
                DiagnosticDescriptors.AmbiguousCollectionBacklink,
                node.Name,
                target.Model.Name,
                entity.Model.Name,
                string.Join(", ", backlinks.Select(x => x.Name))
            ),
        };
    }

    private bool ReportUnknown(ShapeNode node, EntityModel entity) =>
        Report(DiagnosticDescriptors.UnknownQueryColumn, node.Name, entity.Name);

    private bool ReportMissingKey(ShapeNode node, EntityModel entity) =>
        Report(DiagnosticDescriptors.JoinWithoutSingleKey, node.Name, entity.Name);

    private bool Report(DiagnosticDescriptor descriptor, params string[] details)
    {
        diagnostics.Add(
            new DiagnosticInfo(
                descriptor,
                new LocationInfo(filePath, default, default),
                new EquatableArray<string>([queryName, .. details])
            )
        );

        return false;
    }
}
