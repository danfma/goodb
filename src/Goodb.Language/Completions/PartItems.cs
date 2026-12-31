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
            .Concat(
                entity.Indexes.Where(x => x.IsUnique).SelectMany(x => x.Members).Select(x => x.Name)
            )
            .Where(x => PartName.PartOf(x) is not null)
            .Distinct()
            .Select(Item);

    /// <summary>
    /// The parts that a reference which shares holds itself: with its whole name a key has the shared columns too.
    /// </summary>
    public static IEnumerable<Completion> OfSharedReferences(
        CatalogEntity entity,
        CompletionSubject subject
    )
    {
        var naming = subject.Entities.Settings.Naming;

        return EntityColumns
            .ToOne(entity.Model)
            .Where(x => x.HasSharedParts && !x.IsRefused)
            .SelectMany(reference =>
                subject.Catalog.Target(entity, reference) is { } target
                && (
                    reference.HasExplicitKey
                    || subject.Catalog.KeyOf(target, naming).Problem == KeyProblem.None
                )
                    ? subject
                        .Catalog.ColumnsOf(entity, reference, naming)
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
