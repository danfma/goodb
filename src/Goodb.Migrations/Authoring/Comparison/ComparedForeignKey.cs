using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Comparison;

/// <summary>A <c>@foreign_key</c> (076) by what it says, in the names of members, which a column may change under.</summary>
/// <param name="Target">The entity that it refers to.</param>
/// <param name="Members">The names on the side of the entity.</param>
/// <param name="Referred">The names on the side of the target, its primary key written out.</param>
/// <param name="Declaration">What a statement is written from.</param>
internal sealed record ComparedForeignKey(
    QualifiedEntityName Target,
    EquatableArray<string> Members,
    EquatableArray<string> Referred,
    ForeignKeyModel Declaration
)
{
    /// <summary>The member whose kept column holds it; null for a key that is declared.</summary>
    public string? HeldBy => Declaration.Held?.Member;

    public bool SaysTheSameAs(ComparedForeignKey other) =>
        Target == other.Target
        && Members.Equals(other.Members)
        && Referred.Equals(other.Referred)
        && Declaration.OnDelete == other.Declaration.OnDelete
        && Declaration.SqlName == other.Declaration.SqlName;

    public static ComparedForeignKey Of(
        ForeignKeyModel key,
        string module,
        ReferenceTargets targets
    ) =>
        new(
            QualifiedEntityName.From(key.TargetModule ?? module, key.TargetEntity),
            new EquatableArray<string>([.. key.Members.Select(x => x.Name)]),
            new EquatableArray<string>(
                key.TargetMembers.Count == 0 && targets.Target(key) is { } target
                    ? [.. EntityColumns.KeyNames(target)]
                    : [.. key.TargetMembers.Select(x => x.Name)]
            ),
            key
        );
}
