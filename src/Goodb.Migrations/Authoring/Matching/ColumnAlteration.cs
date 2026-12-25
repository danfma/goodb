using Goodb.Migrations.Authoring.Comparison;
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
        && (from.IsReference ? from.Type == to.Type : TypeWidening.Allows(from.Type, to.Type));

    /// <summary>Whether <c>restore</c> may bring a kept column back as that member.</summary>
    /// <param name="kept">The column.</param>
    /// <param name="member">The member of the project.</param>
    /// <param name="keyType">The type that the key of its target has, when it is a reference.</param>
    public static bool Allows(KeptColumn kept, MemberShape member, string? keyType) =>
        (kept.Target is not null) == member.IsReference
        && (
            member.IsReference
                ? kept.Target!.Name == member.Type && TypeWidening.Allows(kept.Type, keyType!)
                : TypeWidening.Allows(kept.Type, member.Type)
        );
}
