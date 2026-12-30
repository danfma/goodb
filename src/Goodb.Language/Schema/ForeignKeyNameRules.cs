using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The rules of <c>@foreign_key(name: "…")</c> (091) that need more than the reference. ORM627: a reference of an
/// <c>external entity</c>, whose foreign keys Goodb neither creates nor changes, so that the name would be of nothing.
/// ORM625: another reference has the same foreign key, and only the name would tell the two apart in the database, which
/// finds a key by what it is.
/// </summary>
internal static class ForeignKeyNameRules
{
    public static IEnumerable<DiagnosticInfo> Problems(
        EntityModel entity,
        ReferenceTargets referred,
        NamingConvention convention
    )
    {
        var references = EntityColumns.ToOne(entity).ToList();
        var named = references.Where(x => x.ForeignKeyName is not null).ToList();

        if (entity.IsExternal)
        {
            return named.Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.ForeignKeyNameOfExternalEntity,
                x.ForeignKeyName!.Location,
                new EquatableArray<string>([entity.Name, x.Name])
            ));
        }

        return named
            .Select(x =>
                (
                    Reference: x,
                    Twin: references.FirstOrDefault(y =>
                        y.Name != x.Name && AreOneKey(entity, x, y, referred, convention)
                    )
                )
            )
            .Where(x => x.Twin is not null)
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.InvalidForeignKeyName,
                x.Reference.ForeignKeyName!.Location,
                new EquatableArray<string>([
                    x.Reference.Name,
                    $"'{x.Twin!.Name}' is over the same columns and refers to the same ones, so the two are one foreign key, "
                        + "which has one name; leave one of the references out",
                ])
            ));
    }

    private static bool AreOneKey(
        EntityModel entity,
        ReferenceModel one,
        ReferenceModel other,
        ReferenceTargets referred,
        NamingConvention convention
    ) =>
        referred.Target(one) is { } target
        && ReferenceEquals(target, referred.Target(other))
        && PairsOf(entity, one, referred, convention) is { Count: > 0 } pairs
        && pairs.SetEquals(PairsOf(entity, other, referred, convention));

    private static HashSet<(string Column, string Referenced)> PairsOf(
        EntityModel entity,
        ReferenceModel reference,
        ReferenceTargets referred,
        NamingConvention convention
    ) =>
        [
            .. referred
                .ColumnsOf(entity, reference, convention)
                .Select(x => (x.Column, x.Referenced)),
        ];
}
