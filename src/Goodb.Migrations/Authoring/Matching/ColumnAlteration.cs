using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Matching;

/// <summary>What <c>alter</c> and <c>restore</c> can make of a column.</summary>
internal static class ColumnAlteration
{
    /// <summary>
    /// Whether <c>alter</c> may make the one member of the other: no <c>declare</c> is needed. What the database computes
    /// (116) has no value to change, and is made again.
    /// </summary>
    public static bool Allows(MemberShape from, MemberShape to) =>
        from.IsComputed
        || to.IsComputed
        || from.IsReference == to.IsReference
            && from.IsGenerated == to.IsGenerated
            && (
                from.IsReference
                    ? from.Type == to.Type && from.OwnReferenced.SequenceEqual(to.OwnReferenced)
                    : TypeWidening.Allows(from.Type, to.Type)
                        && ColumnTypeChange.Allows(to.Type, from.ColumnType, to.ColumnType)
                        && TypeSize.Holds(to.Size, from.Size)
            );

    /// <summary>Whether a column of a reference may take the type of the other one, with its values.</summary>
    public static bool Allows(ReferenceColumn from, ReferenceColumn to) =>
        TypeWidening.Allows(from.DslType, to.DslType)
        && ColumnTypeChange.Allows(to.DslType, from.ColumnType, to.ColumnType)
        && TypeSize.Holds(to.Size, from.Size);

    /// <summary>Whether all the columns of a reference may take the types of the others: the same names, and no more.</summary>
    public static bool AllowsAll(
        IReadOnlyList<ReferenceColumn> from,
        IReadOnlyList<ReferenceColumn> to
    ) => from.Count == to.Count && from.All(x => to.Any(y => x.Column == y.Column && Allows(x, y)));

    /// <summary>Whether <c>restore</c> may bring a kept column back as that member.</summary>
    /// <param name="kept">The column.</param>
    /// <param name="member">The member of the project.</param>
    /// <param name="entity">The entity of the project that has the member.</param>
    /// <param name="target">The entity that it refers to, when it is a reference.</param>
    public static bool Allows(
        KeptColumn kept,
        MemberShape member,
        EntityShape entity,
        EntityShape? target
    ) =>
        (kept.Target is not null) == member.IsReference
        && (
            member.IsReference
                ? !member.IsAllShared
                    && kept.Target!.HasNameOf(entity.TargetOf(member))
                    && Holds(kept, member, entity, target)
                : TypeWidening.Allows(kept.Type, member.Type)
                    && ColumnTypeChange.Allows(member.Type, kept.ColumnType, member.ColumnType)
                    && TypeSize.Holds(member.Size, kept.Size)
        );

    // Whether each kept column comes back to a part of the key of a type that takes its values.
    private static bool Holds(
        KeptColumn kept,
        MemberShape member,
        EntityShape entity,
        EntityShape? target
    )
    {
        if (member.IsAllShared)
        {
            return false;
        }

        if (!kept.IsOfAKey)
        {
            if (member.Parts.Count > 1)
            {
                return false;
            }

            var own = entity.SingleOwnColumnOf(member);
            var keyType = own?.DslType ?? target?.SingleKeyType;
            var keyColumnType = own is not null ? own.ColumnType : target?.SingleKeyColumnType;
            var keySize = own is not null ? own.Size : target?.SingleKeySize;

            return keyType is not null
                && TypeWidening.Allows(kept.Type, keyType)
                && ColumnTypeChange.Allows(keyType, kept.ColumnType, keyColumnType)
                && TypeSize.Holds(keySize, kept.Size);
        }

        if (member.Parts.Count == 0)
        {
            var keptParts = kept.Parts.ToList();
            var own = entity.SingleOwnColumnOf(member);

            return !kept.HasOtherParts
                && keptParts.Count == 1
                && member.OwnReferenced.Count == 1
                && keptParts[0].Referenced == member.OwnReferenced[0]
                && own is not null
                && TypeWidening.Allows(keptParts[0].Type, own.DslType)
                && ColumnTypeChange.Allows(own.DslType, keptParts[0].ColumnType, own.ColumnType)
                && TypeSize.Holds(own.Size, kept.Size);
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
}
