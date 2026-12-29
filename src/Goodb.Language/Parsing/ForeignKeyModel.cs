using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>A name of one side of a <c>@foreign_key</c>: a member, or <c>reference.part</c>.</summary>
internal sealed record ForeignKeyName(string Name, LocationInfo Location);

/// <summary>What <c>on_delete:</c> takes (076).</summary>
internal static class ForeignKeyActionWords
{
    private static readonly IReadOnlyDictionary<string, ForeignKeyDeleteRule> Actions =
        new Dictionary<string, ForeignKeyDeleteRule>(System.StringComparer.Ordinal)
        {
            ["cascade"] = ForeignKeyDeleteRule.Delete,
            ["set_null"] = ForeignKeyDeleteRule.Null,
            ["restrict"] = ForeignKeyDeleteRule.Restrict,
        };

    public static IEnumerable<string> All => Actions.Keys;

    public static ForeignKeyDeleteRule? ActionOf(string written) =>
        Actions.TryGetValue(written, out var action) ? action : null;
}

/// <summary>An <c>on_delete:</c> as it is written, with the action that it names, if it names one.</summary>
internal readonly record struct DeleteClause
{
    private DeleteClause(string written, ForeignKeyDeleteRule? action)
    {
        Written = written;
        Action = action;
    }

    public string Written { get; }

    public ForeignKeyDeleteRule? Action { get; }

    public static DeleteClause From(string written)
    {
        if (written is null)
        {
            throw new System.ArgumentNullException(nameof(written));
        }

        return new(written, ForeignKeyActionWords.ActionOf(written));
    }
}

/// <summary>
/// A foreign key that no reference declares (076): <c>@foreign_key(a, b) -> Target(c, d)</c>. It is a constraint alone,
/// with no member and nothing in C#.
/// </summary>
/// <param name="Members">The names on the side of the entity that declares it.</param>
/// <param name="TargetEntity">The entity that it refers to.</param>
/// <param name="TargetModule">The module of that entity, once it is known.</param>
/// <param name="TargetMembers">The names on the side of the target; none for its primary key.</param>
/// <param name="OnDelete">What <c>on_delete:</c> says, or null.</param>
/// <param name="SqlName">What <c>name:</c> pins, or null.</param>
/// <param name="Location">Where the annotation is named.</param>
internal sealed record ForeignKeyModel(
    EquatableArray<ForeignKeyName> Members,
    string TargetEntity,
    string? TargetModule,
    EquatableArray<ForeignKeyName> TargetMembers,
    DeleteClause? OnDelete,
    string? SqlName,
    LocationInfo Location
)
{
    /// <summary>Where the target is named.</summary>
    public required LocationInfo TargetLocation { get; init; }

    /// <summary>The trait that declares it, or null (035).</summary>
    public string? Trait { get; init; }

    /// <summary>Whether several modules declare the name of the target, which is then told.</summary>
    public bool IsAmbiguous { get; init; }

    /// <summary>
    /// What keeps it in the database after its declaration left the schema: the columns of a kept member. Null for a key
    /// that the entity declares.
    /// </summary>
    public HeldSide? Held { get; init; }

    /// <summary>The target as written, with its module when it has one.</summary>
    public string TargetAsWritten =>
        TargetModule is null ? TargetEntity : TargetModule + "." + TargetEntity;

    /// <summary>Whether <paramref name="entity"/> is the target.</summary>
    public bool Means(EntityModel entity) =>
        entity.Name == TargetEntity && (TargetModule is null || entity.Module == TargetModule);

    /// <summary>Whether every name on its side is of the member, with which it is then kept.</summary>
    public bool IsOverOnly(string member) => Members.All(x => PartName.MemberOf(x.Name) == member);

    /// <summary>Whether both say the same: the names, the target, <c>on_delete:</c> and the written name.</summary>
    public bool SaysTheSameAs(ForeignKeyModel other) =>
        TargetEntity == other.TargetEntity
        && TargetModule == other.TargetModule
        && OnDelete == other.OnDelete
        && SqlName == other.SqlName
        && Members.Select(x => x.Name).SequenceEqual(other.Members.Select(x => x.Name))
        && TargetMembers.Select(x => x.Name).SequenceEqual(other.TargetMembers.Select(x => x.Name));
}

/// <summary>The side of a foreign key that is kept: the member that was there, and the columns that stay.</summary>
internal sealed record HeldSide(string Member, EquatableArray<KeySideColumn> Columns);
