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
    private readonly HashSet<string> _unmoved = [];

    private BlockedEntities(SchemaMatch match, ReplayedSchema replayed)
    {
        _match = match;
        _replayed = replayed;
    }

    public static Blockage Of(SchemaMatch match, ReplayedSchema replayed)
    {
        var blocked = new BlockedEntities(match, replayed);
        blocked.BlockModulesThatCannotMove();
        blocked.BlockSharedColumns();
        blocked.BlockDroppedTargets();
        blocked.BlockKeylessTargets();

        // What one of these blocks holds names and keys, which may block another.
        var known = -1;

        while (known < blocked._reasons.Count)
        {
            known = blocked._reasons.Count;
            blocked.BlockSharedTables();
            blocked.BlockHeldNames();
            blocked.BlockReferrers();
            blocked.BlockHeldKeys();
        }

        return new Blockage(blocked._reasons, blocked._unmoved);
    }

    // A module takes its tables to its new database schema at once, so none of it is written while one of them would
    // land on a kept table.
    private void BlockModulesThatCannotMove()
    {
        // What is kept, comes back or is about to be kept.
        var kept = _match
            .LeftBehind.Concat(_match.Pairs.Where(x => x.IsRestored).Select(x => x.Source))
            .Concat(_match.GoneEntities)
            .ToList();

        var live = _match
            .Pairs.Where(x => !x.IsRestored)
            .Select(x => x.Source)
            .Concat(_match.GoneEntities);

        foreach (var entity in live.Where(x => _match.Moved.Contains(x.Module)))
        {
            var taken = kept.FirstOrDefault(x =>
                x.QualifiedName != entity.QualifiedName && IsOnTableOf(entity, x)
            );

            if (taken is null)
            {
                continue;
            }

            _unmoved.Add(entity.Module);

            var reason =
                $"Module `{entity.Module}` cannot move to the schema \"{entity.Table.Schema}\": `{entity.Name}` would "
                + $"take the table of the kept `{taken.QualifiedName}`.";

            var waiting = _match
                .NewEntities.Concat(_match.Pairs.Select(x => x.Target))
                .Where(x => x.Module == entity.Module)
                .Select(x => x.QualifiedName)
                .DefaultIfEmpty($"{entity.Module}.");

            foreach (var name in waiting.ToList())
            {
                Block(name, reason);
            }
        }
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
        // A blocked entity stays where it is, live or kept.
        var left = _match
            .GoneEntities.Select(x => (Entity: x, IsKept: false))
            .Concat(_match.LeftBehind.Select(x => (Entity: x, IsKept: true)))
            .Concat(
                _match
                    .Pairs.Where(x => _reasons.ContainsKey(x.QualifiedName))
                    .Select(x => (Entity: x.Source, IsKept: x.IsRestored))
            )
            .ToList();

        var moving = _match
            .NewEntities.Concat(
                _match.Pairs.Where(x => !x.Source.HasTableOf(x.Target)).Select(x => x.Target)
            )
            .ToList();

        foreach (var entity in moving)
        {
            var others = left.Where(x =>
                x.Entity.QualifiedName != entity.QualifiedName && IsOnTableOf(entity, x.Entity)
            );

            foreach (var (other, isKept) in others)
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

    // 'restore entity' brings every reference of the entity, and one to an entity without a key cannot come.
    private void BlockKeylessTargets()
    {
        foreach (var pair in _match.Pairs.Where(x => x.IsRestored))
        {
            var keyless = pair.Kept!.References.Where(x =>
                x.Target is { Entity: not null } && !HasKeyAfterwards(pair.Module, x.Target.Name)
            );

            foreach (var column in keyless)
            {
                Block(
                    pair.QualifiedName,
                    $"`{pair.Name}.{column.Member}` refers to {column.Target!.Name}, which has no key of one member: its "
                        + "column has to go first, with its data."
                );
                Block(pair.QualifiedName, $"alter entity {pair.Name} {{ drop {column.Member}; }}");
            }
        }
    }

    private bool HasKeyAfterwards(string module, string entity) =>
        _match
            .Pairs.Select(x => x.Target)
            .Concat(_match.NewEntities)
            .FirstOrDefault(x => x.Module == module && x.Name == entity)
            is { } target
            ? target.Key.Count == 1
            : _replayed.HasSingleKey(module, entity);

    // A kept table and a kept column hold the names of their keys and 'unique's in their database schema, which
    // nothing else of the schema may then take. The names of the checks of a table matter in that table alone.
    private void BlockHeldNames()
    {
        var held = HeldNames().ToList();

        var free = _match
            .NewEntities.Concat(_match.Pairs.Select(x => x.Target))
            .Where(x => !_reasons.ContainsKey(x.QualifiedName));

        foreach (var entity in free.ToList())
        {
            foreach (var constraint in entity.Constraints.Where(IsIndex))
            {
                var holder = held.FirstOrDefault(x =>
                    MemberDeclarations.IsSameName(x.Schema, entity.Table.Schema!)
                    && MemberDeclarations.IsSameName(x.Name, constraint.DatabaseName)
                    && !(x.Entity == entity.QualifiedName && constraint.Members.Contains(x.Member))
                );

                if (holder.Name is not null)
                {
                    Block(
                        entity.QualifiedName,
                        $"\"{constraint.DatabaseName}\" is the name of a constraint that `{holder.Entity}` keeps: "
                            + "give the one of the schema another with `name:`."
                    );
                }
            }
        }
    }

    // The names that stay: those of kept tables, and of each 'unique' that a column keeps or is about to.
    private IEnumerable<(string Schema, string Entity, string? Member, string Name)> HeldNames()
    {
        var left = _match.GoneEntities.Concat(_match.LeftBehind).ToList();

        var schemas = left.Concat(_match.Pairs.Select(x => x.Target))
            .ToDictionary(x => x.QualifiedName, x => x.Table.Schema!);

        var tables = left.SelectMany(entity =>
            entity
                .Constraints.Where(IsIndex)
                .Select(x =>
                    (entity.Table.Schema!, entity.QualifiedName, (string?)null, x.DatabaseName)
                )
        );

        // A column that comes back in this migration gives its name up.
        var columns = _replayed
            .KeptColumns.Where(x => x.Unique is not null && !ComesBack(x))
            .Select(x => (Column: x, Entity: $"{x.Module}.{x.Entity}"))
            .Where(x => schemas.ContainsKey(x.Entity))
            .Select(x => (schemas[x.Entity], x.Entity, (string?)x.Column.Member, x.Column.Unique!));

        var leaving = _match.Pairs.SelectMany(pair =>
            pair.Difference.GoneMembers.SelectMany(member =>
                pair.Source.ConstraintsOf(member.Name)
                    .Where(x => x.Role == ConstraintRole.Unique)
                    .Select(x =>
                        (
                            pair.Target.Table.Schema!,
                            pair.QualifiedName,
                            (string?)member.Name,
                            x.DatabaseName
                        )
                    )
            )
        );

        // A blocked entity stays as it is, live or kept, with its names.
        var unchanged = _match
            .Pairs.Where(x => _reasons.ContainsKey(x.QualifiedName))
            .SelectMany(pair =>
                pair.Source.Constraints.Where(IsIndex)
                    .SelectMany(x =>
                        x.Members.Select(member =>
                            (
                                pair.Source.Table.Schema!,
                                pair.QualifiedName,
                                (string?)member,
                                x.DatabaseName
                            )
                        )
                    )
            );

        return tables.Concat(columns).Concat(leaving).Concat(unchanged);
    }

    private bool ComesBack(KeptColumn column) =>
        _match.Pairs.Any(x =>
            x.Module == column.Module
            && x.Name == column.Entity
            && !_reasons.ContainsKey(x.QualifiedName)
            && x.Target.Member(column.Member) is not null
        );

    private static bool IsIndex(ConstraintShape constraint) =>
        constraint.Role is ConstraintRole.PrimaryKey or ConstraintRole.Unique;

    // A reference that is new, or comes back, needs its target and the key of it: one that is not written yet has
    // neither for sure.
    private void BlockReferrers()
    {
        var waitedFor = _match
            .NewEntities.Concat(
                _match
                    .Pairs.Where(x => x.IsRestored || !x.Source.Key.SequenceEqual(x.Target.Key))
                    .Select(x => x.Target)
            )
            .Select(x => x.QualifiedName)
            .ToHashSet();

        var referrers = _match
            .NewEntities.Select(x => (Target: x, Source: default(EntityShape)))
            .Concat(
                _match.Pairs.Select(x =>
                    (x.Target, Source: x.IsRestored ? null : (EntityShape?)x.Source)
                )
            )
            .ToList();

        var grows = true;

        while (grows)
        {
            grows = false;

            foreach (var (entity, source) in referrers)
            {
                if (_reasons.ContainsKey(entity.QualifiedName))
                {
                    continue;
                }

                var waits = entity.Members.FirstOrDefault(x =>
                    x.IsReference
                    && source?.Member(x.Name)?.Type != x.Type
                    && _reasons.ContainsKey($"{entity.Module}.{x.Type}")
                    && waitedFor.Contains($"{entity.Module}.{x.Type}")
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

    // What stays live as it is goes on referring to the key that its target has: that key cannot change under it.
    private void BlockHeldKeys()
    {
        var unchanged = _match
            .Pairs.Where(x => _reasons.ContainsKey(x.QualifiedName) && !x.IsRestored)
            .Select(x => x.Source)
            .Concat(_match.GoneEntities.Except(KeptThings.InOrder(_match, _reasons)))
            .ToList();

        foreach (var pair in _match.Pairs.Where(HasAnotherKey))
        {
            var referrer = unchanged.FirstOrDefault(x =>
                x.Module == pair.Module && x.Members.Any(y => y.IsReference && y.Type == pair.Name)
            );

            if (referrer is not null && !_reasons.ContainsKey(pair.QualifiedName))
            {
                Block(
                    pair.QualifiedName,
                    $"The key of `{pair.Name}` waits for `{referrer.Name}`, which refers to it and is not written yet."
                );
            }
        }
    }

    private static bool HasAnotherKey(EntityPair pair) =>
        !pair.Source.Key.SequenceEqual(pair.Target.Key)
        || pair.Source.Key.Any(x =>
            pair.Target.Member(x) is { } member
            && !TypeWidening.Allows(pair.Source.Member(x)!, member)
        );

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

/// <summary>What <c>create</c> leaves for later.</summary>
/// <param name="Reasons">The comments of each blocked entity, by its <c>module.Name</c>.</param>
/// <param name="UnmovedModules">The modules whose database schema is not changed yet.</param>
internal sealed record Blockage(
    IReadOnlyDictionary<string, List<string>> Reasons,
    IReadOnlySet<string> UnmovedModules
);
