using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// What an <c>alter</c> that makes a value a relation, or a relation a value, does to the entity and to those that refer
/// to it (086).
/// </summary>
internal sealed class MemberConversions(ReplayedMigration migration, ReplayedEntity entity)
{
    private ReplayedDatabase Database => migration.Database;

    /// <summary>
    /// The conversion that takes the member to what it is in <paramref name="restated"/>, or null. A <c>declare</c> has
    /// none: what it says of the rules over the member is what it said before there were conversions, or a file that a
    /// database ran would give another schema.
    /// </summary>
    public MemberConversion? Of(EntityModel restated, string member)
    {
        if (migration.IsDeclared)
        {
            return null;
        }

        var before = entity.Model.References.FirstOrDefault(x => x.Name == member);
        var after = restated.References.FirstOrDefault(x => x.Name == member);

        return (before, after) switch
        {
            (null, { } relation) => MemberConversion.ToRelation(
                relation,
                Database.References.Named(entity, relation.TargetEntity) is null
                    ? null
                    : ColumnsOf(restated, relation)
            ),
            ({ } relation, null) => MemberConversion.ToValue(
                relation,
                ColumnsOf(entity.Model, relation)
            ),
            _ => null,
        };
    }

    /// <summary>Refuses, with what to write, a relation in the place of a value that something needs as it is.</summary>
    public bool Refuse(
        MemberConversion? conversion,
        EntityModel converted,
        string member,
        LocationInfo location
    )
    {
        if (
            conversion is not { IsToRelation: true }
            || ReasonToStay(conversion, converted, member) is not { } reason
        )
        {
            return false;
        }

        var relation = converted.References.First(x => x.Name == member);

        migration.Refuse(
            location,
            $"{entity.Name}.{member} stays a value: {reason}. Leave the member as it was, and add a relation that shares "
                + $"it: 'add …: {relation.TargetEntity} by ({SharingWith(relation, member)})'."
        );

        return true;
    }

    /// <summary>Those that refer to the entity by the member go on naming its column.</summary>
    public void FollowParts(MemberConversion conversion, LocationInfo location)
    {
        foreach (var (owner, reference) in Database.References.Of(entity))
        {
            var followed = conversion.FollowPart(owner.Model, reference);

            if (followed != owner.Model)
            {
                Database.Replace(owner, followed, Database.Touch(location));
            }
        }
    }

    // A key of one member is a value. One that refers to its own entity leaves it
    // without a key to be read by, which is told where the change is written.
    private string? ReasonToStay(MemberConversion conversion, EntityModel converted, string member)
    {
        var relation = converted.References.First(x => x.Name == member);

        if (
            EntityColumns.KeyMemberNames(entity.Model).SequenceEqual([member])
            && Database.References.Named(entity, relation.TargetEntity) != entity
        )
        {
            return "it is the whole primary key, which no relation is";
        }

        var sharing = entity.Model.References.FirstOrDefault(x =>
            x.Name != member && x.KeyParts.Any(y => y.SharedWith == member)
        );

        if (conversion.SharesParts && sharing is not null)
        {
            return $"'{sharing.Name}' shares it, and shares no part of a relation";
        }

        return conversion.IsReadWhole(entity.Model, out var rule)
            ? $"{rule} reads it, and reads no part of a relation"
            : null;
    }

    private string SharingWith(ReferenceModel relation, string member)
    {
        var target = Database.References.Named(entity, relation.TargetEntity);

        var parts =
            relation.HasExplicitKey
                ? relation.KeyParts.Select(x =>
                    x.IsShared ? x.Written : $"{x.Part} shared with {member}"
                )
            : target is null ? [$"… shared with {member}"]
            : EntityColumns.KeyMemberNames(target.Model).Select(x => $"{x} shared with {member}");

        return string.Join(", ", parts);
    }

    private IReadOnlyList<ReferenceColumn> ColumnsOf(EntityModel model, ReferenceModel relation) =>
        Database
            .References.TargetsOf(entity, model)
            .ColumnsOf(model, relation, Database.Convention);
}
