using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Annotations;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// A <c>@unique</c> or <c>@primary</c> that names a reference has the columns that the reference shares too (040). The
/// rule is as strong, but it is a constraint over columns that nobody wrote, so those are said.
/// </summary>
internal static class KeyColumnWarnings
{
    public static IEnumerable<DiagnosticInfo> Problems(
        IEnumerable<EntityModel> entities,
        ReferenceTargets targets,
        NamingConvention convention
    ) => InheritedProblems.ToldOnce(entities, x => Of(x, targets, convention));

    private static IEnumerable<DiagnosticInfo> Of(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        var references = EntityColumns
            .ToOne(entity)
            .Where(x => x.HasSharedParts)
            .GroupBy(x => x.Name)
            .ToDictionary(x => x.Key, x => targets.ColumnsOf(entity, x.First(), convention));

        if (references.Count == 0)
        {
            yield break;
        }

        var columnsByName = EntityColumns.ColumnsByMember(
            entity,
            x => targets.ColumnsOf(entity, x, convention),
            convention
        );

        var keys = entity.Constraints.Where(x =>
            x.Kind is ConstraintKind.Primary or ConstraintKind.Unique
        );

        foreach (var key in keys)
        {
            // A whole reference names the columns of its own, and no shared one.
            var named = new HashSet<string>(
                key.Targets.SelectMany(x =>
                    references.TryGetValue(x, out var whole) ? whole.Own().Select(y => y.Column)
                    : columnsByName.TryGetValue(x, out var columns) ? columns
                    : []
                ),
                StringComparer.Ordinal
            );

            foreach (var name in key.Targets.Distinct(StringComparer.Ordinal))
            {
                if (!references.TryGetValue(name, out var columns))
                {
                    continue;
                }

                var unnamed = columns.Where(x => x.IsShared && !named.Contains(x.Column)).ToList();

                if (unnamed.Count > 0)
                {
                    yield return Warning(key, entity, name, unnamed, columns);
                }
            }
        }
    }

    private static DiagnosticInfo Warning(
        ConstraintModel key,
        EntityModel entity,
        string reference,
        IReadOnlyList<ReferenceColumn> unnamed,
        IReadOnlyList<ReferenceColumn> columns
    )
    {
        var ownParts = columns
            .Own()
            .Select(x => PartName.Of(reference, x.Path[0]))
            .Distinct()
            .ToList();

        var suggested =
            ownParts.Count > 0
                ? Quoted(ownParts)
                : Quoted(unnamed.Select(x => x.Holder!).Distinct());

        return new DiagnosticInfo(
            DiagnosticDescriptors.UnnamedKeyColumn,
            key.Location,
            new EquatableArray<string>([
                RuleNaming.Quoted(
                    key.IsNamedAsRule,
                    key.Kind == ConstraintKind.Primary ? "primary" : "unique"
                ),
                entity.Name,
                reference,
                Quoted(unnamed.Select(x => x.Column)),
                Quoted(unnamed.Select(x => x.Holder!).Distinct()),
                suggested,
            ])
        );
    }

    private static string Quoted(IEnumerable<string> names) =>
        string.Join(", ", names.Select(x => $"'{x}'"));
}
