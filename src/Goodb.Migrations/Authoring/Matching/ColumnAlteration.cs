using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Matching;

/// <summary>What <c>alter</c> and <c>restore</c> can make of a column.</summary>
internal static class ColumnAlteration
{
    /// <summary>Whether <c>alter</c> may make the one member of the other: no <c>declare</c> is needed.</summary>
    public static bool Allows(MemberShape from, MemberShape to) =>
        from.IsReference == to.IsReference
        && from.IsGenerated == to.IsGenerated
        && (
            from.IsReference
                ? from.Type == to.Type && HoldsTheSameParts(from.Parts, to.Parts)
                : TypeWidening.Allows(from.Type, to.Type)
                    && ColumnTypeChange.Allows(to.Type, from.ColumnType, to.ColumnType)
        );

    /// <summary>Whether <c>restore</c> may bring a kept column back as that member.</summary>
    /// <param name="kept">The column.</param>
    /// <param name="member">The member of the project.</param>
    /// <param name="entity">The entity of the project that has the member.</param>
    /// <param name="keyType">The type that the key of its target has, when it is a reference.</param>
    /// <param name="keyColumnType">The column type of that key, when it has one.</param>
    public static bool Allows(
        KeptColumn kept,
        MemberShape member,
        EntityShape entity,
        string? keyType,
        DatabaseColumnType? keyColumnType
    ) =>
        (kept.Target is not null) == member.IsReference
        && (
            member.IsReference
                ? kept.Target!.HasNameOf(entity.TargetOf(member))
                    && Holds(kept, member, keyType, keyColumnType)
                : TypeWidening.Allows(kept.Type, member.Type)
                    && ColumnTypeChange.Allows(member.Type, kept.ColumnType, member.ColumnType)
        );

    // Whether each kept column comes back to a part of the key of a type that takes its values.
    private static bool Holds(
        KeptColumn kept,
        MemberShape member,
        string? keyType,
        DatabaseColumnType? keyColumnType
    )
    {
        if (member.Parts.Count == 0)
        {
            return !kept.IsOfAKey
                && keyType is not null
                && TypeWidening.Allows(kept.Type, keyType)
                && ColumnTypeChange.Allows(keyType, kept.ColumnType, keyColumnType);
        }

        return !kept.HasOtherParts
            && kept.Parts.Count() == member.Parts.Count
            && member.Parts.All(x =>
                kept.Parts.Any(y =>
                    y.NameWhenKept == x.NameWhenKept
                    && TypeWidening.Allows(y.Type, x.Type)
                    && ColumnTypeChange.Allows(x.Type, y.ColumnType, x.ColumnType)
                )
            );
    }

    private static bool HoldsTheSameParts(
        EquatableArray<KeptPart> from,
        EquatableArray<KeptPart> to
    ) => from.Select(x => x.Referenced).SequenceEqual(to.Select(x => x.Referenced));
}
