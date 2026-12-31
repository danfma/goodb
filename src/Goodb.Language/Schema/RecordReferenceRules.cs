using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Records;
using Goodb.SourceGeneration.Views;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What a reference of a record can be (049, 055 FR-004, 086): any entity key (single-part primary key, composite
/// primary key, or explicit <c>by (…)</c> alternate key without <c>shared</c>).
/// </summary>
internal static class RecordReferenceRules
{
    public static IEnumerable<DiagnosticInfo> Problems(
        IEnumerable<RecordModel> records,
        IReadOnlyList<EntityModel> entities,
        IReadOnlyList<string> traits,
        NamingConvention convention,
        System.Func<ReferenceModel, bool> isRecord,
        System.Func<ReferenceModel, bool> isViewTarget
    )
    {
        var targets = ReferenceTargets.Of(entities);

        return records.SelectMany(record =>
            record
                .References.Select(reference =>
                    Problem(
                        record,
                        reference,
                        entities,
                        targets,
                        traits,
                        convention,
                        isRecord,
                        isViewTarget
                    )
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
        NamingConvention convention,
        System.Func<ReferenceModel, bool> isRecord,
        System.Func<ReferenceModel, bool> isViewTarget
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
                    $"'{reference.Name}' of '{record.Name}' is a record; a record holds values and entity keys only",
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

            if (isViewTarget(reference))
            {
                return ViewTargets.Refused(reference);
            }

            return new DiagnosticInfo(
                DiagnosticDescriptors.UndefinedLinkTarget,
                reference.TargetLocation,
                new EquatableArray<string>([reference.Name, reference.TargetAsWritten])
            );
        }

        if (reference.Kind != ReferenceKind.Ref)
        {
            return new DiagnosticInfo(
                DiagnosticDescriptors.InvalidRecord,
                reference.NameLocation ?? record.Location,
                new EquatableArray<string>([
                    $"'{reference.Name}' of '{record.Name}' is a collection; a record has values and entity keys only",
                ])
            );
        }

        // 'shared' on a record reference was already reported as ORM633 by RecordReader.
        // What the parser refused of a part was reported as ORM628.
        if (reference.KeyParts.Any(x => x.IsMeantShared))
        {
            return null;
        }

        if (
            ReferenceKeyTypes.ForKeyParts(
                target,
                reference.KeyParts,
                targets,
                convention,
                out var error
            )
            is not null
        )
        {
            return null;
        }

        return new DiagnosticInfo(
            DiagnosticDescriptors.InvalidKeyParameterClause,
            reference.ByLocation ?? reference.NameLocation ?? record.Location,
            new EquatableArray<string>([
                $"'{reference.Name}' of record '{record.Name}': {error ?? $"'{target.Name}' has no matching key"}",
            ])
        );
    }
}
