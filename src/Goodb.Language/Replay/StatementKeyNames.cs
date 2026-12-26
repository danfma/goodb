using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// Holds a <c>keep</c> and a <c>restore</c> of one <c>alter entity</c> to the names that the statement gives to the parts
/// of the key: those of an entity that refers to itself, or to one whose key leads to it. The whole statement is one
/// change of the table, so that a kept column is found by the name that it has on the other side of it.
/// </summary>
internal sealed class StatementKeyNames
{
    private readonly ReplayedMigration _migration;
    private readonly ReplayedEntity _entity;
    private readonly bool _keeps;

    // With the names that each had when it came to the statement: before the first rename, or at its 'restore'.
    private readonly List<NamedReference> _references = [];

    private bool _isRenaming;

    public StatementKeyNames(
        ReplayedMigration migration,
        ReplayedEntity entity,
        AlterEntity statement
    )
    {
        _migration = migration;
        _entity = entity;
        _keeps = statement.Changes.Any(x => x is KeepMember);
    }

    private ReplayedDatabase Database => _migration.Database;

    /// <summary>Before a member is renamed or written anew, which may give a part of a key another name.</summary>
    public void BeforeRename()
    {
        if (!_keeps || _isRenaming)
        {
            return;
        }

        _isRenaming = true;

        _references.AddRange(
            EntityColumns
                .ToOne(_entity.Model)
                .Where(x => _references.All(y => y.Member != x.Name))
                .Select(x => Named(x, restored: null))
                .ToList()
        );
    }

    /// <summary>After a member of the entity took another name.</summary>
    public void Renamed(string from, string to)
    {
        var at = _references.FindIndex(x => x.Member == from);

        if (at >= 0)
        {
            _references[at] = _references[at] with { Member = to };
        }
    }

    /// <summary>After a member of the entity is gone: another one may take its name.</summary>
    public void Left(string member) => _references.RemoveAll(x => x.Member == member);

    /// <summary>Takes the names that a reference came back to.</summary>
    public void Restored(ReferenceModel reference, LocationInfo location) =>
        _references.Add(Named(reference, location));

    /// <summary>Whether a reference would be kept after the parts of its key took other names, which it says.</summary>
    public bool RefuseKeep(string member, LocationInfo location)
    {
        if (
            _migration.IsDeclared
            || _references.FirstOrDefault(x => x.Member == member) is not { } reference
            || !HasOtherColumns(reference)
        )
        {
            return false;
        }

        if (reference.Restored is { } restored)
        {
            RefuseRestore(reference, restored);
            _references.Remove(reference);

            return true;
        }

        _migration.Refuse(
            location,
            $"{_entity.Name}.{member} would be kept with the columns of other parts of the key of {reference.Target}, "
                + $"which this statement renamed; write 'alter entity {_entity.Name} {{ keep {reference.WasCalled}; }}' "
                + "above it."
        );

        return true;
    }

    /// <summary>Whether references came back before the parts of their key took other names, which it says of each.</summary>
    public bool RefuseRestores()
    {
        if (_migration.IsDeclared)
        {
            return false;
        }

        var isRefused = false;

        foreach (var reference in _references)
        {
            if (reference.Restored is { } restored && HasOtherColumns(reference))
            {
                RefuseRestore(reference, restored);
                isRefused = true;
            }
        }

        return isRefused;
    }

    private void RefuseRestore(NamedReference reference, LocationInfo restored) =>
        _migration.Refuse(
            restored,
            $"{_entity.Name}.{reference.Member} would come back to the columns of other parts of the key of "
                + $"{reference.Target}, which this statement renames; write 'alter entity {_entity.Name} {{ restore "
                + $"{reference.WasCalled}: …; }}' above it."
        );

    private bool HasOtherColumns(NamedReference reference) =>
        _entity.Model.References.FirstOrDefault(x => x.Name == reference.Member) is { } now
        && !SuffixesOf(now).SequenceEqual(reference.Suffixes);

    private NamedReference Named(ReferenceModel reference, LocationInfo? restored) =>
        new(
            reference.Name,
            reference.Name,
            reference.TargetEntity,
            restored,
            SuffixesOf(reference)
        );

    // What names each column of the reference after its own name, in the order of the key.
    private IReadOnlyList<string> SuffixesOf(ReferenceModel reference) =>
        [
            .. Database
                .References.TargetsOf(_entity, _entity.Model)
                .ColumnsOf(_entity.Model, reference, Database.Convention)
                .Own()
                .Select(x => x.Suffix(Database.Convention)),
        ];

    /// <param name="Member">What the reference is called now.</param>
    /// <param name="WasCalled">And what it was called when this was taken.</param>
    /// <param name="Target">The name of the entity it refers to.</param>
    /// <param name="Restored">Where the statement restores it, or none.</param>
    /// <param name="Suffixes">What named each of its columns.</param>
    private sealed record NamedReference(
        string Member,
        string WasCalled,
        string Target,
        LocationInfo? Restored,
        IReadOnlyList<string> Suffixes
    );
}
