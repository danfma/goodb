using Goodb.Migrations.Authoring.Comparison;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>The types that <c>alter</c> may take a column to (specs/031, "Members").</summary>
internal static class TypeWidening
{
    public static bool Allows(string from, string to) =>
        from == to
        || (from, to)
            is
                ("Byte", "Short" or "Int" or "Long")
                or
                ("Short", "Int" or "Long")
                or
                ("Int", "Long" or "Decimal")
                or
                ("Long", "Decimal")
                or
                ("Float", "Double")
                or
                ("Char", "String");

    /// <summary>Whether <c>alter</c> may make the one member of the other: no <c>declare</c> is needed.</summary>
    public static bool Allows(MemberShape from, MemberShape to) =>
        from.IsReference == to.IsReference
        && from.IsGenerated == to.IsGenerated
        && (from.IsReference ? from.Type == to.Type : Allows(from.Type, to.Type));

    /// <summary>Whether <c>restore</c> may bring a kept column back as that member.</summary>
    /// <param name="kept">The column.</param>
    /// <param name="member">The member of the project.</param>
    /// <param name="keyType">The type that the key of its target has, when it is a reference.</param>
    public static bool Allows(KeptColumn kept, MemberShape member, string? keyType) =>
        (kept.Target is not null) == member.IsReference
        && (
            member.IsReference
                ? kept.Target!.Name == member.Type && Allows(kept.Type, keyType!)
                : Allows(kept.Type, member.Type)
        );
}
