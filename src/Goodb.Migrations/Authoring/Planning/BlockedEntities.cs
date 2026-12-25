using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The entities that <c>create</c> cannot write yet, each with what a person has to write first (specs/031, "What
/// <c>create</c> writes"). Nothing is written for them, nor for what would not stand without them.
/// </summary>
internal sealed class BlockedEntities
{
    private readonly SchemaMatch _match;
    private readonly ReplayedSchema _replayed;
    private readonly Dictionary<string, List<string>> _reasons = [];

    private BlockedEntities(SchemaMatch match, ReplayedSchema replayed)
    {
        _match = match;
        _replayed = replayed;
    }

    /// <summary>The comments of each blocked entity, by its <c>module.Name</c>.</summary>
    public static IReadOnlyDictionary<string, List<string>> Of(
        SchemaMatch match,
        ReplayedSchema replayed
    )
    {
        var blocked = new BlockedEntities(match, replayed);
        blocked.BlockSharedColumns();
        blocked.BlockSharedTables();
        blocked.BlockDroppedTargets();
        blocked.BlockReferrers();

        return blocked._reasons;
    }

    private void BlockSharedColumns()
    {
        foreach (var pair in _match.Pairs)
        {
            foreach (var member in pair.Target.Members)
            {
                if (HolderOf(pair, member) is { } holder)
                {
                    Block(
                        pair.QualifiedName,
                        $"`{pair.Name}.{member.Name}` takes the column \"{member.Column}\" of `{holder}`: decide "
                            + "between a rename and another column."
                    );
                    Block(
                        pair.QualifiedName,
                        $"alter entity {pair.Name} {{ rename {holder} to {member.Name}; }}"
                    );
                }
            }
        }
    }

    // The member, live and leaving or kept, whose column a member that is new to the column would take.
    private static string? HolderOf(EntityPair pair, MemberShape member)
    {
        var old = pair.Source.Member(member.Name);

        if (old is not null && MemberDeclarations.IsSameName(old.Column, member.Column))
        {
            return null;
        }

        var live = pair.Source.Members.FirstOrDefault(x =>
            x.Name != member.Name
            && MemberDeclarations.IsSameName(x.Column, member.Column)
            // Two members that stay and exchange their columns are renamed through a name aside.
            && (old is null || pair.Target.Member(x.Name) is null)
        );

        return live?.Name
            ?? pair.KeptColumns.FirstOrDefault(x =>
                x.Member != member.Name && MemberDeclarations.IsSameName(x.Column, member.Column)
            )?.Member;
    }

    private void BlockSharedTables()
    {
        var left = _match
            .GoneEntities.Select(x => (Entity: x, IsKept: false))
            .Concat(_match.LeftBehind.Select(x => (Entity: x, IsKept: true)))
            .ToList();

        var moving = _match
            .NewEntities.Concat(
                _match.Pairs.Where(x => !x.Source.HasTableOf(x.Target)).Select(x => x.Target)
            )
            .ToList();

        foreach (var entity in moving)
        {
            foreach (var (other, isKept) in left.Where(x => IsOnTableOf(entity, x.Entity)))
            {
                var name = other.Module == entity.Module ? other.Name : other.QualifiedName;

                Block(
                    entity.QualifiedName,
                    $"`{entity.Name}` has the table of `{name}`: if it is the same entity, write this instead."
                );

                if (isKept)
                {
                    Block(entity.QualifiedName, $"restore entity {name};");
                }

                Block(entity.QualifiedName, $"rename entity {name} to {entity.Name};");
            }
        }
    }

    // Either database has one name for the two, which is enough to refuse the second.
    public static bool IsOnTableOf(EntityShape one, EntityShape other) =>
        (one.Table.Schema == other.Table.Schema && one.Table.Name == other.Table.Name)
        || one.SqliteTable == other.SqliteTable;

    private void BlockDroppedTargets()
    {
        foreach (var pair in _match.Pairs)
        {
            var dropped = (pair.Kept?.References ?? [])
                .Concat(
                    pair.KeptColumns.Where(x =>
                        pair.Target.Member(x.Member) is { IsReference: true } member
                        && x.Target?.Name == member.Type
                    )
                )
                .Where(x => x.Target is { Entity: null });

            foreach (var column in dropped)
            {
                Block(
                    pair.QualifiedName,
                    $"`{pair.Name}.{column.Member}` referred to a {column.Target!.Name} that was dropped: its column "
                        + "has to go first, with its data."
                );
                Block(pair.QualifiedName, $"alter entity {pair.Name} {{ drop {column.Member}; }}");
            }
        }
    }

    // What refers to an entity that is not written yet cannot be written either.
    private void BlockReferrers()
    {
        var missing = _match
            .NewEntities.Concat(_match.Pairs.Where(x => x.IsRestored).Select(x => x.Target))
            .ToList();

        var referrers = _match.NewEntities.Concat(_match.Pairs.Select(x => x.Target)).ToList();
        var grows = true;

        while (grows)
        {
            grows = false;

            foreach (var entity in referrers.Where(x => !_reasons.ContainsKey(x.QualifiedName)))
            {
                var waits = entity.Members.FirstOrDefault(x =>
                    x.IsReference
                    && _reasons.ContainsKey($"{entity.Module}.{x.Type}")
                    && missing.Any(y => y.Module == entity.Module && y.Name == x.Type)
                );

                if (waits is not null)
                {
                    Block(
                        entity.QualifiedName,
                        $"`{entity.Name}` waits for `{waits.Type}`, which is not written yet."
                    );
                    grows = true;
                }
            }
        }
    }

    private void Block(string entity, string comment)
    {
        if (!_reasons.TryGetValue(entity, out var comments))
        {
            comments = [];
            _reasons[entity] = comments;
        }

        if (!comments.Contains(comment))
        {
            comments.Add(comment);
        }
    }
}
