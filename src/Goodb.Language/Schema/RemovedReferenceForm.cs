using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Disambiguates legacy parenthesized options on a to-one reference (<c>Target(a: b)</c>): when any option name matches
/// a member of the target entity, reports removed <c>ORM105</c> pointing to <c>by (…)</c>; otherwise reports
/// <c>ORM300</c> for a collection option written on a reference (086).
/// </summary>
internal static class RemovedReferenceForm
{
    public static DiagnosticInfo? Diagnose(ReferenceModel reference, EntityModel? referred)
    {
        if (
            referred is null
            || reference.HasExplicitKey
            || reference.AmbiguousCollectionOptions.Count == 0
        )
        {
            return null;
        }

        var pairs = reference.AmbiguousCollectionOptions;

        var matchesMember = pairs.Any(pair =>
            referred.Properties.Any(x => x.Name == pair.Part)
            || EntityColumns.ToOne(referred).Any(x => x.Name == pair.Part)
        );

        if (!matchesMember)
        {
            return new DiagnosticInfo(
                DiagnosticDescriptors.InvalidCollectionOption,
                pairs[0].Location,
                new EquatableArray<string>([CollectionOptions.RefusalOf(reference.Name)])
            );
        }

        var (oldForm, newForm) = ReferenceKeyClauseReader.FormatRemovedSharedForm(
            reference.TypeName,
            leadingQuestion: false,
            trailingQuestion: !reference.IsRequired,
            pairs
        );

        return new DiagnosticInfo(
            DiagnosticDescriptors.RemovedDeclarationSyntax,
            pairs[0].Location,
            new EquatableArray<string>([
                $"'{oldForm}'",
                $"'{newForm}' (listing every part of the target key; tooling/convert-annotations rewrites it)",
            ])
        );
    }
}
