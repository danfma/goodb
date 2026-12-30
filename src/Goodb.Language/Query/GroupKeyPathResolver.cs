using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// Resolves, validates, and diagnoses reads into composite and alternate group key parts (086, 087).
/// </summary>
internal sealed class GroupKeyPathResolver(UnitContext unit, List<DiagnosticInfo> diagnostics)
{
    /// <summary>Returns an example working leaf path under <paramref name="name"/> for composite key diagnostics.</summary>
    public string? ExamplePart(GroupKeySymbol groupKey, NameExpression name)
    {
        if (groupKey.Value.Key is not { } composite)
        {
            return null;
        }

        var columns = MatchedParts(composite, name.Segments);

        if (columns.Count == 0)
        {
            return null;
        }

        var prefixLength = name.Segments.Count - 2;
        var suffix = columns[0].Path.Skip(prefixLength);

        return name.Path + "." + string.Join(".", suffix);
    }

    /// <summary>Whether <paramref name="segments"/> names a whole or partial composite group key rather than a scalar part.</summary>
    public bool IsCompositePath(GroupKeySymbol groupKey, EquatableArray<NameSegment> segments)
    {
        if (groupKey.Value.Key is not { } composite)
        {
            return false;
        }

        if (segments.Count == 2)
        {
            return true;
        }

        var matched = MatchedParts(composite, segments);

        if (matched.Count == 0)
        {
            return false;
        }

        var path = segments.Skip(2).Select(x => x.Text).ToList();

        return KeyPathMetadata.PartAt(unit.Entities, composite.Entity, path, declarations: [])
                is { } part
            && !IsScalarPart(composite.Entity, path, part.Entity, matched);
    }

    /// <summary>Reads a nested key part or sub-key of <paramref name="key"/> along <paramref name="name"/>.</summary>
    public Operand? ReadPart(GroupSymbol group, GroupKeySymbol key, NameExpression name)
    {
        if (!ValidateNoConditionalAccess(name))
        {
            return null;
        }

        if (key.Value.Key is not { } composite)
        {
            Report(
                DiagnosticDescriptors.InvalidGroupKeyOrRows,
                name.Segments[2].Location,
                $"'{group.Name}.{key.Name}' is a group key value, not a joined row; write 'by {name.Segments[2].Text} = …' in 'group … by' to group by its member"
            );

            return null;
        }

        var path = name.Segments.Skip(2).Select(x => x.Text).ToList();
        var matched = MatchedParts(composite, name.Segments);

        if (matched.Count == 0)
        {
            ReportInvalidPart(group, key, composite, name);

            return null;
        }

        unit.Names?.Add(name.Segments[1].Location, key.Name, key.SymbolKind, key.Declaration);

        if (
            KeyPathMetadata.PartAt(unit.Entities, composite.Entity, path, declarations: [])
            is not { } part
        )
        {
            return null;
        }

        RecordMemberDeclarations(name, part.Declarations);

        return IsScalarPart(composite.Entity, path, part.Entity, matched)
            ? matched[0].Operand
            : BuildSubKeyOperand(key, composite, path, part.Entity, matched);
    }

    private bool ValidateNoConditionalAccess(NameExpression name)
    {
        for (var i = 2; i < name.Segments.Count; i++)
        {
            if (!name.Segments[i].IsConditional)
            {
                continue;
            }

            Report(
                DiagnosticDescriptors.NeedlessConditionalAccess,
                name.Segments[i].Location,
                name.Segments[i - 1].Text,
                name.Segments[i].Text
            );

            return false;
        }

        return true;
    }

    private void RecordMemberDeclarations(
        NameExpression name,
        IReadOnlyList<LocationInfo?> declarations
    )
    {
        for (var i = 0; i < declarations.Count && i + 2 < name.Segments.Count; i++)
        {
            if (declarations[i] is { } declared)
            {
                unit.Names?.Add(
                    name.Segments[i + 2].Location,
                    name.Segments[i + 2].Text,
                    NameKind.Member,
                    declared
                );
            }
        }
    }

    private Operand BuildSubKeyOperand(
        GroupKeySymbol key,
        CompositeValue composite,
        List<string> path,
        CatalogEntity partEntity,
        List<KeyPartEntry> matched
    ) =>
        new(matched[0].Operand.Sql, GoodbType.From(partEntity.Model.Name))
        {
            Absence = key.Value.Absence,
            Key = new CompositeValue(
                partEntity,
                [.. matched.Select(x => x.Operand)],
                [
                    .. matched.Select(x =>
                        KeyPathMetadata.ReferredColumn(
                            unit.Entities,
                            unit.Convention,
                            composite.Entity,
                            x.Column,
                            path
                        )
                    ),
                ]
            )
            {
                OtherKeyPart = SubKeyOtherPart(composite.Entity, path, partEntity, matched),
                PartPaths =
                [
                    .. matched.Select(x => (IReadOnlyList<string>)[.. x.Path.Skip(path.Count)]),
                ],
            },
        };

    private bool IsScalarPart(
        CatalogEntity rootEntity,
        List<string> path,
        CatalogEntity partEntity,
        List<KeyPartEntry> matched
    )
    {
        if (matched.Count != 1)
        {
            return false;
        }

        if (matched[0].Path.Count == path.Count)
        {
            return true;
        }

        return ExpectedKeyColumnCount(rootEntity, path, partEntity) == 1;
    }

    private string? SubKeyOtherPart(
        CatalogEntity rootEntity,
        List<string> path,
        CatalogEntity partEntity,
        List<KeyPartEntry> matched
    )
    {
        if (
            ReferenceAt(rootEntity, path) is var (owner, reference)
            && KeyPathMetadata.OtherKeyPartOf(unit.Entities, unit.Convention, owner, reference)
                is { } otherPart
        )
        {
            return otherPart;
        }

        var expectedColumns = ExpectedKeyColumnCount(rootEntity, path, partEntity);

        return matched.Count < expectedColumns && matched[0].Path.Count > path.Count
            ? string.Join(".", matched[0].Path.Skip(path.Count))
            : null;
    }

    private int ExpectedKeyColumnCount(
        CatalogEntity rootEntity,
        List<string> path,
        CatalogEntity partEntity
    ) =>
        ReferenceAt(rootEntity, path) is var (owner, reference)
            ? unit
                .Entities.ColumnsOf(owner, reference, unit.Convention)
                .GroupKeyColumns(partEntity.Model)
                .Count
            : unit.Entities.KeyOf(partEntity, unit.Convention).Columns.Count;

    private (CatalogEntity Owner, ReferenceModel Reference)? ReferenceAt(
        CatalogEntity rootEntity,
        List<string> path
    )
    {
        var owner = rootEntity;

        for (var i = 0; i < path.Count; i++)
        {
            if (
                owner.Model.References.FirstOrDefault(x =>
                    x.Kind == ReferenceKind.Ref && x.Name == path[i]
                )
                is not { } reference
            )
            {
                return null;
            }

            if (i == path.Count - 1)
            {
                return (owner, reference);
            }

            if (unit.Entities.Target(owner, reference) is not { } next)
            {
                return null;
            }

            owner = next;
        }

        return null;
    }

    private List<KeyPartEntry> MatchedParts(
        CompositeValue composite,
        EquatableArray<NameSegment> segments
    )
    {
        var entries = KeyPartEntries(composite);

        if (segments.Count == 2)
        {
            return entries;
        }

        var path = segments.Skip(2).Select(x => x.Text).ToList();

        return
        [
            .. entries.Where(x =>
                x.Path.Count >= path.Count && x.Path.Take(path.Count).SequenceEqual(path)
            ),
        ];
    }

    private List<KeyPartEntry> KeyPartEntries(CompositeValue composite) =>
        composite.PartPaths is { } paths && paths.Count == composite.Parts.Count
            ? paths
                .Select((p, i) => new KeyPartEntry(p, composite.Held[i], composite.Parts[i]))
                .ToList()
            : unit
                .Entities.KeyOf(composite.Entity, unit.Convention)
                .Columns.Select(x => new KeyPartEntry(x.Path, x.Column, composite.Part(x.Column)!))
                .ToList();

    // Walks a failing key-part path step by step so nested keys report the exact segment and entity that failed.
    private void ReportInvalidPart(
        GroupSymbol group,
        GroupKeySymbol key,
        CompositeValue composite,
        NameExpression name
    )
    {
        var entries = KeyPartEntries(composite);
        var entity = composite.Entity;
        var prefix = new List<string>();

        for (var i = 2; i < name.Segments.Count; i++)
        {
            var segment = name.Segments[i];
            prefix.Add(segment.Text);

            var stillMatches = entries.Any(x =>
                x.Path.Count >= prefix.Count && x.Path.Take(prefix.Count).SequenceEqual(prefix)
            );

            if (!stillMatches)
            {
                var ownerPath = string.Join(".", name.Segments.Take(i).Select(x => x.Text));

                if (entity.HasMember(segment.Text))
                {
                    Report(
                        DiagnosticDescriptors.InvalidGroupKeyOrRows,
                        segment.Location,
                        $"'{segment.Text}' is not part of the key of '{ownerPath}'; write 'by {segment.Text} = …' in 'group … by' to group by it"
                    );
                }
                else
                {
                    Report(
                        DiagnosticDescriptors.UnknownQueryColumn,
                        segment.Location,
                        unit.Name,
                        segment.Text,
                        entity.Model.Name
                    );
                }

                return;
            }

            if (
                entity.Model.References.FirstOrDefault(x =>
                    x.Kind == ReferenceKind.Ref && x.Name == segment.Text
                )
                    is { } reference
                && unit.Entities.Target(entity, reference) is { } next
            )
            {
                entity = next;
            }
        }

        Report(
            DiagnosticDescriptors.InvalidGroupKeyOrRows,
            name.Segments[2].Location,
            $"'{name.Segments[2].Text}' is not part of the key of '{group.Name}.{key.Name}'; write 'by {name.Segments[2].Text} = …' in 'group … by' to group by it"
        );
    }

    private void Report(
        DiagnosticDescriptor descriptor,
        LocationInfo location,
        params string[] arguments
    ) =>
        diagnostics.Add(
            new DiagnosticInfo(descriptor, location, new EquatableArray<string>(arguments))
        );

    private readonly record struct KeyPartEntry(
        IReadOnlyList<string> Path,
        string Column,
        Operand Operand
    );
}
