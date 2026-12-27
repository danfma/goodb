using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Records;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What a reference of a record can be (055 FR-004): the composite key of an entity of its file, as a reference of an
/// entity reaches only those (ORM002).
/// </summary>
internal static class RecordReferenceRules
{
    public static IEnumerable<DiagnosticInfo> Problems(
        IEnumerable<RecordModel> records,
        IReadOnlyList<EntityModel> entities
    )
    {
        var targets = ReferenceTargets.Of(entities);

        return records.SelectMany(record =>
            record
                .References.Select(reference => Problem(record, reference, targets))
                .OfType<DiagnosticInfo>()
        );
    }

    private static DiagnosticInfo? Problem(
        RecordModel record,
        ReferenceModel reference,
        ReferenceTargets targets
    )
    {
        if (targets.Target(reference) is not { } target)
        {
            return new DiagnosticInfo(
                DiagnosticDescriptors.UndefinedLinkTarget,
                reference.TargetLocation,
                new EquatableArray<string>([reference.Name, reference.TargetAsWritten])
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
