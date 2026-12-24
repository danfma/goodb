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
    IReadOnlyDictionary<string, (EntityModel Entity, string Schema)> entities,
    List<DiagnosticInfo> diagnostics
)
{
    /// <summary>Validates the shape of <paramref name="entity"/>; returns whether it can be planned.</summary>
    public bool Validate(EquatableArray<ShapeNode> nodes, EntityModel entity) =>
        Validate(nodes, entity, isElement: false);

    private bool Validate(EquatableArray<ShapeNode> nodes, EntityModel entity, bool isElement)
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
                : entity.Properties.Any(x => x.Name == node.Name) || ReportUnknown(node, entity);
        }

        return isValid;
    }

    private bool ValidateReference(ShapeNode node, EntityModel entity, bool isElement)
    {
        var reference = entity.References.FirstOrDefault(x => x.Name == node.Name);

        if (reference is null || !entities.TryGetValue(reference.TargetEntity, out var target))
        {
            return ReportUnknown(node, entity);
        }

        if (reference.Kind == ReferenceKind.Ref)
        {
            return Validate(node.Children, target.Entity, isElement);
        }

        if (isElement)
        {
            return Report(DiagnosticDescriptors.NestedShapeCollection, node.Name);
        }

        var backlinks = Backlinks.Of(target.Entity, entity);

        return backlinks.Count switch
        {
            0 => Report(
                DiagnosticDescriptors.CollectionWithoutBacklink,
                node.Name,
                target.Entity.Name,
                entity.Name
            ),
            1 => Validate(node.Children, target.Entity, isElement: true),
            _ => Report(
                DiagnosticDescriptors.AmbiguousCollectionBacklink,
                node.Name,
                target.Entity.Name,
                entity.Name,
                string.Join(", ", backlinks.Select(x => x.Name))
            ),
        };
    }

    private bool ReportUnknown(ShapeNode node, EntityModel entity) =>
        Report(DiagnosticDescriptors.UnknownQueryColumn, node.Name, entity.Name);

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
