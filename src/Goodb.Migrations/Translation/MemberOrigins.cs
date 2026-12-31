using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Translation;

/// <summary>A member of an entity, by what the entity is rather than by its name.</summary>
internal readonly record struct MemberKey(int Entity, string Member);

/// <summary>
/// What the statements of a unit say that its two states do not: which member each member was, what the rows that
/// exist get, and the constraints and indexes that are removed by their names.
/// </summary>
internal sealed class MemberOrigins
{
    // The members that are not what their name says, each with what they were; null for one that is new.
    private readonly Dictionary<MemberKey, string?> _origins = [];

    private readonly Dictionary<MemberKey, MemberDefault> _fills = [];
    private readonly List<(int Entity, string Name)> _removedByName = [];
    private readonly List<(int Entity, string Name, DatabaseName? Database)> _removedChecks = [];
    private readonly List<(int Entity, string Name)> _removedIndexes = [];

    public IReadOnlyList<(int Entity, string Name)> RemovedByName => _removedByName;

    /// <summary>The checks that <c>remove @check</c> names, each in one database or in both (061).</summary>
    public IReadOnlyList<(int Entity, string Name, DatabaseName? Database)> RemovedChecks =>
        _removedChecks;

    public IReadOnlyList<(int Entity, string Name)> RemovedIndexes => _removedIndexes;

    /// <summary>The members that have another name than they had, each by the one that it has, with the one it had.</summary>
    public IEnumerable<(MemberKey Member, string Was)> Renamed =>
        _origins
            .Where(x => x.Value is not null && x.Value != x.Key.Member)
            .Select(x => (x.Key, x.Value!));

    public static MemberOrigins Of(ReplayUnit unit) => Of(unit.Steps);

    public static MemberOrigins Of(IEnumerable<ReplayStep> steps)
    {
        var origins = new MemberOrigins();

        foreach (var step in steps)
        {
            origins.Read(step);
        }

        return origins;
    }

    /// <summary>The name that the member had before the unit, or null for one that the unit brings.</summary>
    public string? Before(MemberKey member) =>
        _origins.TryGetValue(member, out var was) ? was : member.Member;

    public ColumnLiteral? Fill(MemberKey member, string type) =>
        _fills.TryGetValue(member, out var value)
            ? ColumnLiteral.OrNone(
                ColumnDefaults.Of(
                    new PropertyModel(member.Member, type, type, false, false, false)
                    {
                        Default = value,
                        Place = ValueCollectionType.StorageOfColumnType(type),
                    }
                )
            )
            : null;

    private void Read(ReplayStep step)
    {
        switch (step)
        {
            case MemberStep member:
                Read(member);
                break;

            // A 'declare' is one step: what it says of its members is in its changes.
            case { Statement: Declare declare }:
                Read(declare, step);
                break;
        }
    }

    private void Read(MemberStep step)
    {
        var name = (step.Alteration.Entity.Module!, step.Alteration.Entity.Name);

        // The name that the entity has after the step, or had before it when the step takes it away.
        if (
            IdsByName(step.After).TryGetValue(name, out var id)
            || IdsByName(step.Before).TryGetValue(name, out id)
        )
        {
            Read(id, step.Change);
        }
    }

    // The statements of a 'declare' are followed in order, since one may give an entity the name that the next alters.
    private void Read(Declare declare, ReplayStep step)
    {
        var entities = IdsByName(step.Before);

        foreach (var statement in declare.Changes)
        {
            switch (statement)
            {
                case RenameEntity { From: var from, To: var to }
                    when entities.Remove((from.Module!, from.Name), out var renamed):
                    entities[(to.Module!, to.Name)] = renamed;
                    break;
                case RenameModule { From: var from, To: var to }:
                    Move(entities, from.Name, to.Name);
                    break;
                case AlterEntity alteration
                    when entities.TryGetValue(
                        (alteration.Entity.Module!, alteration.Entity.Name),
                        out var altered
                    ):
                    foreach (var change in alteration.Changes)
                    {
                        Read(altered, change);
                    }

                    break;
            }
        }
    }

    private void Read(int entity, MemberChange change)
    {
        switch (change)
        {
            case AddMember add:
                _origins[new(entity, add.Member.Name)] = null;
                Filled(entity, add.Member);
                break;
            case AlterMember alter:
                Filled(entity, alter.Member);
                break;
            case RestoreMember restore:
                Filled(entity, restore.Member);
                break;
            case RenameMember rename:
                Rename(entity, rename.From.Name, rename.To.Name);
                break;
            case DropMember drop:
                _origins[new(entity, drop.Member.Name)] = null;
                _fills.Remove(new(entity, drop.Member.Name));
                break;
            case RemoveConstraintByName removal:
                _removedByName.Add((entity, removal.Name));
                break;
            case RemoveCheck removal:
                _removedChecks.Add((entity, removal.Name, removal.Database));
                break;
            case RemoveIndex removal:
                _removedIndexes.Add((entity, removal.Name));
                break;
        }
    }

    private void Rename(int entity, string from, string to)
    {
        var (was, now) = (new MemberKey(entity, from), new MemberKey(entity, to));

        _origins[now] = Before(was);
        _origins[was] = null;

        if (_fills.Remove(was, out var value))
        {
            _fills[now] = value;
        }
    }

    private void Filled(int entity, MigrationMember member)
    {
        if (member.Fill is GivenFill { Value: var value })
        {
            _fills[new(entity, member.Name)] = value;
        }
    }

    private static void Move(
        Dictionary<(string Module, string Name), int> entities,
        string from,
        string to
    )
    {
        foreach (var (name, id) in entities.Where(x => x.Key.Module == from).ToList())
        {
            entities.Remove(name);
            entities[(to, name.Name)] = id;
        }
    }

    private static Dictionary<(string Module, string Name), int> IdsByName(SchemaState state) =>
        state
            .Identities.Select(x => (Key: (x.Module, x.Entity), x.Id))
            .Concat(state.Entities.Select(x => (Key: (x.Module, x.Entity.Name), x.Id)))
            .ToDictionary(x => x.Key, x => x.Id);
}
