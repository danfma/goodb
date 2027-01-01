using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// Reports the shapes that <see cref="ShapePlanner"/> cannot plan: members that do not exist and collections whose
/// elements cannot be found.
/// </summary>
internal sealed class ShapeValidator(
    string queryName,
    EntityCatalog entities,
    List<DiagnosticInfo> diagnostics,
    NameIndex? names = null
)
{
    private RowMembers RowMembers => entities.Functions.Written.RowMembers;

    /// <summary>Validates the shape of <paramref name="entity"/>; returns whether it can be planned.</summary>
    /// <param name="nodes">The members of the shape.</param>
    /// <param name="entity">The entity they are read from.</param>
    /// <param name="recordType">
    /// The record that holds them, or <see langword="null"/> where they are read and none is written.
    /// </param>
    /// <param name="into">The type of the user that holds them instead of the record, or <see langword="null"/>.</param>
    public bool Validate(
        EquatableArray<ShapeNode> nodes,
        CatalogEntity entity,
        string recordType,
        IntoTarget? into
    ) => Validate(nodes, entity, recordType, into, isElement: false);

    /// <summary>As the other overload, for the shape of an element of a collection.</summary>
    public bool Validate(
        EquatableArray<ShapeNode> nodes,
        CatalogEntity entity,
        string? recordType,
        IntoTarget? into,
        bool isElement
    )
    {
        var clashes = recordType is null ? [] : Clashes(nodes, entity, recordType, into);
        diagnostics.AddRange(clashes);

        var isValid = clashes.Count == 0;

        foreach (var written in nodes)
        {
            var node = TableCollectionNodes.Expanded(written, entity.Model);
            Say(written, entity);

            if (node is { IsSingleMember: true, Into: { } target })
            {
                isValid = Report(
                    target.Location,
                    DiagnosticDescriptors.IntoAfterOneMember,
                    node.Name
                );
            }

            // A computed member is checked where it is translated.
            if (node.Value is not null)
            {
                continue;
            }

            if (TableCollectionNodes.IsSelectedOtherwise(written, entity.Model))
            {
                isValid = ReportNotAlone(
                    node,
                    entity.Model,
                    $"'{node.Name}' has a table of its own, and is selected by its name alone"
                );

                continue;
            }

            isValid &=
                node.IsRef || IsReadValues(node, entity.Model)
                    ? ValidateReference(node, entity, recordType, isElement)
                : IsProperty(node.Name, entity.Model) ? true
                : ComputedSelection.IsComputed(node, entity, RowMembers) ? true
                : ValidateReferenceKey(node, entity);
        }

        return isValid;
    }

    // The member that a node names, and those of the path to the one member that stands for the elements.
    private void Say(ShapeNode node, CatalogEntity entity)
    {
        if (names is null || node.Value is not null)
        {
            return;
        }

        names.Member(node.Location, node.Name, entity.Model);
        var reference = entity.Model.References.FirstOrDefault(x => x.Name == node.Name);
        var owner = reference is null ? null : entities.Target(entity, reference);

        for (var i = 0; i < node.Member.Count && owner is not null; i++)
        {
            var written = node.Member[i];
            names.Member(node.MemberLocations[i], written, owner.Model);
            var next = owner.Model.References.FirstOrDefault(x => x.Name == written);
            owner = next is null ? null : entities.Target(owner, next);
        }
    }

    private List<DiagnosticInfo> Clashes(
        EquatableArray<ShapeNode> nodes,
        CatalogEntity entity,
        string recordType,
        IntoTarget? into
    ) =>
        GeneratedName
            .Check(
                new GeneratedType(recordType, $"a member of the shape of query '{queryName}'")
                {
                    IsOfTheUser = into is not null,
                },
                nodes.Select(x => Declared(x, entity))
            )
            .ToList();

    private static DeclaredMember Declared(ShapeNode node, CatalogEntity entity)
    {
        var declared =
            node.IsRef && node.Value is null
                ? SelectedMembers.Shaped(node.Name, node.Location)
                : SelectedMembers.Selected(node.Name, node.Location);

        return declared with
        {
            IsOfAnEntity = node.Value is null && !entity.IsOfQueries,
        };
    }

    private static bool IsReadValues(ShapeNode node, EntityModel entity) =>
        entity.StorageOf(node.Name) is { IsReadByRows: true };

    private bool ValidateReference(
        ShapeNode node,
        CatalogEntity entity,
        string? recordType,
        bool isElement
    )
    {
        var nestedType = recordType is null
            ? null
            : GroupName.NestedTypeName(recordType, node.Name);

        var reference = entity.Model.References.FirstOrDefault(x => x.Name == node.Name);

        // Values have no members for a shape to read.
        if (
            node.IsRef
            && (
                IsReadValues(node, entity.Model)
                || entity.Model.Properties.Any(x => x.Name == node.Name && x.IsValueCollection)
            )
        )
        {
            return Report(node, DiagnosticDescriptors.ShapeOfValues, node.Name);
        }

        if (reference is null && node.IsSingleMember && IsProperty(node.Name, entity.Model))
        {
            return ReportNotAlone(
                node,
                entity.Model,
                $"'{node.Name}' is no collection; one member can stand only for the elements of one"
            );
        }

        if (reference is null || entities.Target(entity, reference) is not { } target)
        {
            return ReportUnknown(node, entity.Model);
        }

        if (reference.Kind == ReferenceKind.Ref)
        {
            if (node.IsSingleMember)
            {
                return ReportNotAlone(
                    node,
                    target.Model,
                    "one member can stand only for the elements of a collection"
                );
            }

            return !reference.HasExplicitKey && !EntityColumns.HasIdentity(target.Model)
                ? ReportMissingKey(node, target.Model)
                : Validate(node.Children, target, nestedType, node.Into, isElement);
        }

        if (isElement)
        {
            return Report(node, DiagnosticDescriptors.NestedShapeCollection, node.Name);
        }

        if (
            !CollectionRules.CanBeRead(
                reference,
                target.Model,
                x => entities.Target(target, x) is not null,
                x => entities.ColumnsOf(target, x, entities.Naming)
            )
        )
        {
            return false;
        }

        var backlinks = Backlinks.Of(target.Model, entity.Model, reference);

        // The elements refer to their owner by its primary key, or by an explicit unique key (086).
        if (
            backlinks.Count == 1
            && !backlinks[0].HasExplicitKey
            && !EntityColumns.HasIdentity(entity.Model)
        )
        {
            return ReportMissingKey(node, entity.Model);
        }

        if (backlinks.Count == 0 && !EntityColumns.HasIdentity(entity.Model))
        {
            return reference.Owner is not null ? false : ReportMissingKey(node, entity.Model);
        }

        return backlinks.Count switch
        {
            // An 'owner:' that names nothing, or was not read, is reported with the schema.
            0 when reference.Owner is not null => false,
            > 1 when reference.IsOptionRefused => false,
            1 when reference.Storage is not null => true,
            0 => Report(
                node,
                DiagnosticDescriptors.CollectionWithoutBacklink,
                node.Name,
                target.Model.Name,
                entity.Model.Name
            ),
            // The values of a collection with a table are told apart as values are.
            1 when node.IsSingleMember => reference.Place == CollectionStorage.Table
                || CanStandAlone(node, reference, target),
            1 => Validate(node.Children, target, nestedType, node.Into, isElement: true)
                && HasKey(node, reference, target),
            _ => Report(
                node,
                DiagnosticDescriptors.AmbiguousCollectionBacklink,
                node.Name,
                target.Model.Name,
                entity.Model.Name,
                string.Join(", ", backlinks.Select(x => x.Name)),
                backlinks[0].Name
            ),
        };
    }

    // What compares the elements of a Set is read with them.
    private bool HasKey(ShapeNode node, ReferenceModel collection, CatalogEntity element)
    {
        if (collection.Kind != ReferenceKind.Set)
        {
            return true;
        }

        if (ElementKeyPath.Of(collection, element, entities) is not { } key)
        {
            return false;
        }

        var leftOut = SetShapeRules.LeftOut(key, node.Children);

        return leftOut.Count == 0
            || Report(
                node,
                DiagnosticDescriptors.SetShapeWithoutKey,
                node.Name,
                string.Join(" and ", leftOut.Select(x => $"'{x}'")),
                element.Model.Name
            );
    }

    private bool CanStandAlone(ShapeNode node, ReferenceModel collection, CatalogEntity element)
    {
        if (RowMembers.Find(element, node.Member[0]) is not null)
        {
            return ReportNotAlone(
                node,
                element.Model,
                $"an 'extension' computes it, and only what the element holds stands for it; select it in braces, as in '{{ {node.Member[0]} }}'"
            );
        }

        if (
            element.Model.Properties.All(x => x.Name != node.Member[0])
            && element.Model.References.All(x => x.Name != node.Member[0])
        )
        {
            return Report(
                node,
                DiagnosticDescriptors.UnknownQueryColumn,
                node.Member[0],
                element.Model.Name
            );
        }

        var refusal = SingleMemberRules.Refusal(collection, element, node.Member, entities);

        return refusal is null || ReportNotAlone(node, element.Model, refusal);
    }

    private bool ReportNotAlone(ShapeNode node, EntityModel element, string why) =>
        Report(
            node,
            DiagnosticDescriptors.MemberThatCannotStandAlone,
            string.Join(".", node.Member),
            element.Name,
            why
        );

    private bool ReportUnknown(ShapeNode node, EntityModel entity) =>
        Report(node, DiagnosticDescriptors.UnknownQueryColumn, node.Name, entity.Name);

    private bool ReportMissingKey(ShapeNode node, EntityModel entity) =>
        Report(node, DiagnosticDescriptors.JoinWithoutSingleKey, node.Name, entity.Name);

    private bool Report(ShapeNode node, DiagnosticDescriptor descriptor, params string[] details) =>
        Report(node.Location, descriptor, details);

    private bool Report(
        LocationInfo location,
        DiagnosticDescriptor descriptor,
        params string[] details
    )
    {
        diagnostics.Add(
            new DiagnosticInfo(
                descriptor,
                location,
                new EquatableArray<string>([queryName, .. details])
            )
        );

        return false;
    }

    // A to-one reference projected by name alone (e.g. `select b { id; student }`) yields its typed key (086).
    private bool ValidateReferenceKey(ShapeNode node, CatalogEntity entity)
    {
        var reference = entity.Model.References.FirstOrDefault(x =>
            x.Kind == ReferenceKind.Ref && x.Name == node.Name
        );

        if (reference is null || entities.Target(entity, reference) is not { } target)
        {
            return ReportUnknown(node, entity.Model);
        }

        if (!reference.HasExplicitKey && !EntityColumns.HasIdentity(target.Model))
        {
            return ReportMissingKey(node, target.Model);
        }

        return entities.ReferenceKeyOf(entity, reference, entities.Naming) is not null;
    }

    private static bool IsProperty(string name, EntityModel entity) =>
        entity.Properties.Any(x => x.Name == name);
}
