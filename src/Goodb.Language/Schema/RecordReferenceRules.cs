using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Records;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What a reference of a record can be (049, 055 FR-004): the composite key of an entity in its module or project,
/// resolved as any other reference.
/// </summary>
internal static class RecordReferenceRules
{
    public static IEnumerable<DiagnosticInfo> Problems(
        IEnumerable<RecordModel> records,
        IReadOnlyList<EntityModel> entities,
        IReadOnlyList<string> traits,
        System.Func<ReferenceModel, bool> isRecord
    )
    {
        var targets = ReferenceTargets.Of(entities);

        return records.SelectMany(record =>
            record
                .References.Select(reference =>
                    Problem(record, reference, entities, targets, traits, isRecord)
                )
                .OfType<DiagnosticInfo>()
        );
    }

    private static DiagnosticInfo? Problem(
        RecordModel record,
        ReferenceModel reference,
        IReadOnlyList<EntityModel> entities,
        ReferenceTargets targets,
        IReadOnlyList<string> traits,
        System.Func<ReferenceModel, bool> isRecord
    )
    {
        if (reference.IsAmbiguous)
        {
            return null;
        }

        if (isRecord(reference))
        {
            return new DiagnosticInfo(
                DiagnosticDescriptors.InvalidRecord,
                reference.NameLocation ?? record.Location,
                new EquatableArray<string>([
                    $"'{reference.Name}' of '{record.Name}' is a record; a record holds values and composite keys only",
                ])
            );
        }

        if (targets.Target(reference) is not { } target)
        {
            if (entities.FirstOrDefault(x => x.IsTemplate && reference.Means(x)) is { } template)
            {
                return template.Kind.RefusedAsTarget(reference);
            }

            if (reference.TargetModule is null && traits.Contains(reference.TargetEntity))
            {
                return EntityKind.Trait.RefusedAsTarget(reference);
            }

            return new DiagnosticInfo(
                DiagnosticDescriptors.UndefinedLinkTarget,
                reference.TargetLocation,
                new EquatableArray<string>([reference.Name, reference.TargetAsWritten])
            );
        }

        // Another key than the primary one is not held yet (086), and 'by (…)' is not to be left unread.
        if (reference.Kind == ReferenceKind.Ref && reference.HasExplicitKey)
        {
            return new DiagnosticInfo(
                DiagnosticDescriptors.InvalidRecord,
                reference.ByLocation ?? reference.TargetLocation,
                new EquatableArray<string>([
                    $"'{reference.Name}' of '{record.Name}' takes no 'by (…)': a record member holds the primary key "
                        + $"of '{reference.TargetEntity}'; leave 'by (…)' out, or write the parts as value members",
                ])
            );
        }

        if (reference.Kind == ReferenceKind.Ref && EntityColumns.HasCompositeKey(target))
        {
            return null;
        }

        var written =
            reference.Kind == ReferenceKind.Ref
                ? $"write its key as a value member, such as '{reference.Name}_id: Uuid'"
                : "a record has values only";

        return new DiagnosticInfo(
            DiagnosticDescriptors.InvalidRecord,
            reference.NameLocation ?? record.Location,
            new EquatableArray<string>([
                $"'{reference.Name}' of '{record.Name}' is no reference to an entity with a composite key; {written}",
            ])
        );
    }
}
