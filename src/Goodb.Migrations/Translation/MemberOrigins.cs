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
/// exist get, and the constraints that are removed by their names.
/// </summary>
internal sealed class MemberOrigins
{
    // The members that are not what their name says, each with what they were; null for one that is new.
    private readonly Dictionary<MemberKey, string?> _origins = [];

    private readonly Dictionary<MemberKey, MemberDefault> _fills = [];
    private readonly List<(int Entity, string Name)> _removedByName = [];

    public IReadOnlyList<(int Entity, string Name)> RemovedByName => _removedByName;

    public static MemberOrigins Of(ReplayUnit unit)
    {
        var origins = new MemberOrigins();

        foreach (var step in unit.Steps)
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
                    }
                )
            )
            : null;

    private void Read(ReplayStep step)
    {
        switch (step)
        {
            case MemberStep member:
                Read(member.Alteration, member.Change, member);
                break;

            // A 'declare' is one step: what it says of its members is in its changes.
            case { Statement: Declare declare }:
                Read(declare, step);
                break;
        }
    }

    private void Read(Declare declare, ReplayStep step)
    {
        foreach (var alteration in declare.Changes.OfType<AlterEntity>())
        {
            foreach (var change in alteration.Changes)
            {
                Read(alteration, change, step);
            }
        }
    }

    private void Read(AlterEntity alteration, MemberChange change, ReplayStep step)
    {
        var (module, name) = (alteration.Entity.Module!, alteration.Entity.Name);

        // The name that the entity has after the step, or had before it when the step takes it away.
        if ((IdOf(step.After, module, name) ?? IdOf(step.Before, module, name)) is { } id)
        {
            Read(id, change);
        }
    }

    private static int? IdOf(SchemaState state, string module, string name) =>
        state.Identities.FirstOrDefault(x => x.Module == module && x.Entity == name)?.Id
        ?? state.Entities.FirstOrDefault(x => x.Module == module && x.Entity.Name == name)?.Id;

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
}
