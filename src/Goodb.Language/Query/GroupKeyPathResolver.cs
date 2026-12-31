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

    /// <summary>Whether <paramref name="segments"/> names a part, or a sub-key, of a composite key.</summary>
    public bool IsPart(GroupKeySymbol groupKey, EquatableArray<NameSegment> segments) =>
        groupKey.Value.Key is { } composite && MatchedParts(composite, segments).Count > 0;

    /// <summary>Whether <paramref name="segments"/> names a whole or partial typed key rather than a scalar part.</summary>
    public bool IsKeyPath(GroupKeySymbol groupKey, EquatableArray<NameSegment> segments)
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

        return !IsScalarPart(path, matched);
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
            KeyPathMetadata.PartAt(
                unit.Entities,
                owner: null,
                currentRef: null,
                composite.Entity,
                path,
                declarations: []
            )
            is not { } part
        )
        {
            return null;
        }

        RecordMemberDeclarations(name, part.Declarations);

        return IsScalarPart(path, matched)
            ? matched[0].Operand
            : BuildSubKeyOperand(name, key, composite, part, matched);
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

    private Operand? BuildSubKeyOperand(
        NameExpression name,
        GroupKeySymbol key,
        CompositeValue composite,
        KeyPart part,
        List<KeyPartEntry> matched
    )
    {
        // Null is only possible when schema validation already reported an invalid target key for this reference.
        if (
            KeyPathMetadata.ResolveKeyType(unit.Entities, unit.Convention, part)
            is not { } subKeyType
        )
        {
            return null;
        }

        var path = name.Segments.Skip(2).Select(x => x.Text).ToList();

        var subPaths = matched
            .Select(x => (IReadOnlyList<string>)[.. x.Path.Skip(path.Count)])
            .ToList();

        var referred = matched
            .Select(x =>
                KeyPathMetadata.ReferredColumn(
                    unit.Entities,
                    unit.Convention,
                    composite.Entity,
                    x.Column,
                    path
                )
            )
            .ToList();

        var shared =
            part.Owner is not null && part.Reference is not null
                ? new HashSet<string>(
                    unit.Entities.ColumnsOf(part.Owner, part.Reference, unit.Convention)
                        .Where(x => x.IsShared)
                        .Select(x => x.Referenced),
                    System.StringComparer.Ordinal
                )
                : null;

        var preferred = shared is not null ? referred.FindIndex(x => !shared.Contains(x)) : -1;

        var suggestedPath = subPaths[preferred >= 0 ? preferred : 0];

        // The outer key can hold more columns than this one, in another order, so each part is found by what it refers to.
        var byReferred = referred
            .Select(
                (column, index) => new KeyPartEntry(subPaths[index], column, matched[index].Operand)
            )
            .Concat(HeldParts(composite, part, path))
            .GroupBy(x => x.Column, System.StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), System.StringComparer.Ordinal);

        var held = subKeyType.Parts.Select(x => x.Column).Where(byReferred.ContainsKey).ToList();

        // A key of which no part is held has no column to stand for it in an order, a count or a test.
        if (held.Count == 0)
        {
            Report(
                DiagnosticDescriptors.SeveralColumnsForOneValue,
                name.Location,
                $"'{name.Path}' is an entity key, and one value is expected here; name one of its parts, such as '{name.Path}.{string.Join(".", suggestedPath)}'"
            );

            return null;
        }

        var extraParts = byReferred
            .Where(x => !held.Contains(x.Key))
            .Select(x => new CarriedKeyColumn(x.Key, x.Value.Operand))
            .ToList();

        return new Operand(byReferred[held[0]].Operand.Sql, GoodbType.From(part.Entity.Model.Name))
        {
            Absence = key.Value.Absence,
            Key = new CompositeValue(
                part.Entity,
                subKeyType,
                [.. held.Select(x => byReferred[x].Operand)],
                held
            )
            {
                SuggestedPart = suggestedPath.Count > 0 ? string.Join(".", suggestedPath) : null,
                ExtraParts = extraParts,
                PartPaths = [.. held.Select(x => byReferred[x].Path)],
            },
        };
    }

    // Every part of the nested key that the outer key holds, also under another member, which the reference then shares.
    private IEnumerable<KeyPartEntry> HeldParts(
        CompositeValue composite,
        KeyPart part,
        List<string> path
    )
    {
        if (part.Owner is null || part.Reference is null)
        {
            yield break;
        }

        var columns = unit.Entities.ColumnsOf(part.Owner, part.Reference, unit.Convention);

        foreach (var entry in KeyPartEntries(composite))
        {
            var held = KeyPathMetadata.ReferredColumns(
                unit.Entities,
                unit.Convention,
                composite.Entity,
                entry.Column,
                path
            );

            foreach (var column in columns.Where(x => held.Contains(x.Referenced)))
            {
                yield return new KeyPartEntry(column.Path, column.Referenced, entry.Operand);
            }
        }
    }

    private static bool IsScalarPart(List<string> path, List<KeyPartEntry> matched) =>
        matched.Count == 1 && matched[0].Path.Count == path.Count;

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
