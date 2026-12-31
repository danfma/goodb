using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>The <c>reference.part</c> names that a key, an index or an <c>on conflict</c> may write (040, 096).</summary>
internal static class PartItems
{
    /// <summary>Those that a key of the entity, or a partial unique index of it (096), is written with.</summary>
    public static IEnumerable<Completion> OfKeys(EntityModel entity) =>
        UniqueKeys
            .Of(entity)
            .SelectMany(x => x)
            .Concat(entity.UniqueIndexesOverMembers.SelectMany(x => x.Members).Select(x => x.Name))
            .Where(x => PartName.PartOf(x) is not null)
            .Distinct()
            .Select(Item);

    /// <summary>
    /// The parts that a reference which shares holds itself: with its whole name a key has the shared columns too.
    /// </summary>
    public static IEnumerable<Completion> OfSharedReferences(
        CatalogEntity entity,
        CompletionSubject subject
    ) => Of(entity, subject, (reference, _) => reference.HasSharedParts);

    /// <summary>
    /// The parts that a reference of several columns holds itself, for a condition of the schema (096), which takes its
    /// whole name for no value. One of a single column is offered by its name alone.
    /// </summary>
    public static IEnumerable<Completion> OfReferences(
        CatalogEntity entity,
        CompletionSubject subject
    ) => Of(entity, subject, (_, columns) => columns.Count > 1);

    private static IEnumerable<Completion> Of(
        CatalogEntity entity,
        CompletionSubject subject,
        Func<ReferenceModel, IReadOnlyList<ReferenceColumn>, bool> isAsked
    )
    {
        var naming = subject.Entities.Settings.Naming;

        return EntityColumns
            .ToOne(entity.Model)
            .Where(x => !x.IsRefused)
            .SelectMany(reference =>
                subject.Catalog.Target(entity, reference) is { } target
                && (
                    reference.HasExplicitKey
                    || subject.Catalog.KeyOf(target, naming).Problem == KeyProblem.None
                )
                && subject.Catalog.ColumnsOf(entity, reference, naming) is var columns
                && isAsked(reference, columns)
                    ? columns
                        .Own()
                        .Select(x => x.Part)
                        .OfType<string>()
                        .Distinct()
                        .Select(part => Item(PartName.Of(reference.Name, part)))
                    : []
            );
    }

    private static Completion Item(string name) => new(name, CompletionKind.Member);
}
