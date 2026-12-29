using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>The <c>remove</c> changes of an <c>alter entity</c>: each takes constraints or a name away.</summary>
internal sealed class ConstraintRemoval
{
    private readonly ReplayedMigration _migration;
    private readonly ReplayedEntity _entity;

    public ConstraintRemoval(ReplayedMigration migration, ReplayedEntity entity)
    {
        _migration = migration;
        _entity = entity;
    }

    private ReplayedDatabase Database => _migration.Database;

    private ReferenceTargets Targets => Database.References.TargetsOf(_entity, Model);

    private EntityModel Model => _entity.Model;

    public bool Apply(MemberChange change) =>
        change switch
        {
            RemovePrimary removal => Remove(removal),
            RemoveUnique removal => Remove(removal),
            RemoveCheck removal => Remove(removal),
            RemoveTable removal => Remove(removal),
            RemoveDeclaredForeignKey removal => Remove(removal),
            RemoveConstraintByName removal => Remove(removal),
            _ => throw new System.NotSupportedException(change.GetType().Name),
        };

    private bool Remove(RemoveUnique change)
    {
        var members = change.Members.Select(x => x.Name).ToList();

        bool Matches(ConstraintModel constraint, PropertyModel? owner) =>
            constraint.Kind == ConstraintKind.Unique
            && (owner is null ? constraint.Targets.SequenceEqual(members) : IsAlone(owner.Name))
            && (change.Name is null || IsNamed(constraint, owner, change.Name));

        bool IsAlone(string member) => members.Count == 1 && members[0] == member;

        var names = Model
            .Constrained()
            .Where(x => Matches(x.Constraint, x.Owner))
            .Select(x => Model.NameOf(x.Constraint, x.Owner, Targets, Database.Convention))
            .Distinct(System.StringComparer.Ordinal)
            .ToList();

        if (names.Count > 1)
        {
            return RefuseTwo(change, members, names);
        }

        if (names.Count == 1)
        {
            Replace(Model.WithoutConstraints(Matches), change.Location);

            return true;
        }

        // Those that a kept column keeps.
        if (members.Count == 1 && Database.Column(_entity, members[0]) is { } column)
        {
            var found = column.Uniques.Where(x => change.Name is null || change.Name == x).ToList();

            if (found.Count > 1)
            {
                return RefuseTwo(change, members, found);
            }

            if (found.Count == 1)
            {
                Database.ChangeColumn(
                    _entity,
                    Without(column, found[0]),
                    Database.Touch(change.Location)
                );

                return true;
            }
        }

        return Refuse(
            change.Location,
            $"{_entity.Name} has no '@unique({string.Join(", ", members)})'"
                + (change.Name is null ? "." : $" named \"{change.Name}\".")
        );
    }

    private bool RefuseTwo(RemoveUnique change, List<string> members, List<string> names) =>
        Refuse(
            change.Location,
            $"{_entity.Name} has two '@unique({string.Join(", ", members)})', \"{string.Join("\" and \"", names)}\"; "
                + "say which with 'name:'."
        );

    private bool Remove(RemovePrimary change)
    {
        var members = change.Members.Select(x => x.Name).ToList();

        var marked = Model.Properties.Where(x => x.IsPrimary).Select(x => x.Name).ToList();
        var isMarked = marked.Count > 0 && new HashSet<string>(marked).SetEquals(members);

        bool Matches(ConstraintModel constraint, PropertyModel? owner) =>
            constraint.Kind == ConstraintKind.Primary
            && (owner is null ? constraint.Targets.SequenceEqual(members) : isMarked);

        return RemoveMatching(
            Matches,
            change.Location,
            $"{_entity.Name} has no '@primary({string.Join(", ", members)})'."
        );
    }

    private bool Remove(RemoveCheck change) =>
        RemoveMatching(
            (constraint, owner) =>
                constraint.Kind == ConstraintKind.Check
                && (change.Database is null || change.Database == constraint.Database)
                && IsNamed(constraint, owner, change.Name),
            change.Location,
            $"{_entity.Name} has no '@check' named \"{change.Name}\"."
        );

    private bool Remove(RemoveTable change)
    {
        if (Model.NameOverride is null && Model.SchemaOverride is null)
        {
            return Refuse(change.Location, $"{_entity.Name} has no '@table' to remove.");
        }

        Replace(Model with { NameOverride = null, SchemaOverride = null }, change.Location);

        return !EntityStatements.RefuseKeptTable(_migration, _entity, change.Location);
    }

    // By what it says, as a policy.
    private bool Remove(RemoveDeclaredForeignKey change)
    {
        var removed = change.Key with
        {
            TargetModule = change.Key.TargetModule ?? _entity.Module.Name,
        };

        var found = Model.ForeignKeys.FirstOrDefault(x =>
            x.Held is null && x.SaysTheSameAs(removed)
        );

        if (found is null)
        {
            return Refuse(change.Location, $"{_entity.Name} has no such '@foreign_key' to remove.");
        }

        Replace(Model.WithoutForeignKeys(x => ReferenceEquals(x, found)), change.Location);

        return true;
    }

    // "If it is there": a name that the model does not hold changes nothing here.
    private bool Remove(RemoveConstraintByName change)
    {
        var name = change.Name;

        bool Matches(ConstraintModel constraint, PropertyModel? owner) =>
            constraint.Kind != ConstraintKind.Concurrency && IsNamed(constraint, owner, name);

        var matched = Model.Constrained().Where(x => Matches(x.Constraint, x.Owner)).ToList();

        if (!_migration.IsDeclared && matched.Any(x => x.Constraint.Kind == ConstraintKind.Primary))
        {
            return Refuse(
                change.Location,
                $"\"{name}\" is the primary key of {_entity.Name}; a change of key is written with 'declare'."
            );
        }

        if (!_entity.IsKept && ForeignKeyNamed(name) is { } member)
        {
            return Refuse(
                change.Location,
                $"\"{name}\" is the foreign key of {_entity.Name}.{member}, which goes with the member: keep or drop it."
            );
        }

        foreach (var column in Database.ColumnsOf(_entity).ToList())
        {
            if (column.Uniques.Any(x => MemberDeclarations.IsSameName(x, name)))
            {
                Database.ChangeColumn(
                    _entity,
                    Without(column, name),
                    Database.Touch(change.Location)
                );
            }
        }

        if (matched.Count > 0)
        {
            Replace(Model.WithoutConstraints(Matches), change.Location);
        }

        RemoveForeignKeysNamed(name, change.Location);

        return true;
    }

    private void RemoveForeignKeysNamed(string name, LocationInfo location)
    {
        var targets = Targets;
        var table = EntityTables.NameOf(Model, Database.Convention);

        bool IsOfTheName(ForeignKeyModel key)
        {
            var keyName = key.Held is { } held
                ? key.SqlName ?? ForeignKeys.NameOf(table, held.Columns.Select(x => x.Column))
                : ForeignKeySides
                    .Definition(
                        Model,
                        key,
                        targets,
                        Database.SchemaOf(_entity.Module),
                        Database.Convention
                    )
                    ?.Name;

            return keyName is not null && MemberDeclarations.IsSameName(keyName, name);
        }

        if (Model.ForeignKeys.Any(IsOfTheName))
        {
            Replace(Model.WithoutForeignKeys(IsOfTheName), location);
        }
    }

    private bool RemoveMatching(
        System.Func<ConstraintModel, PropertyModel?, bool> matches,
        LocationInfo location,
        string problem
    )
    {
        if (!Model.Constrained().Any(x => matches(x.Constraint, x.Owner)))
        {
            return Refuse(location, problem);
        }

        Replace(Model.WithoutConstraints(matches), location);

        return true;
    }

    private bool IsNamed(ConstraintModel constraint, PropertyModel? owner, string name) =>
        MemberDeclarations.IsSameName(
            Model.NameOf(constraint, owner, Targets, Database.Convention),
            name
        );

    private string? ForeignKeyNamed(string name) =>
        ForeignKeys
            .Named(Model, Targets, Database.Convention)
            .FirstOrDefault(x => MemberDeclarations.IsSameName(x.Name, name))
            .Member;

    private static KeptColumn Without(KeptColumn column, string unique) =>
        column with
        {
            Uniques = new EquatableArray<string>([
                .. column.Uniques.Where(x => !MemberDeclarations.IsSameName(x, unique)),
            ]),
        };

    private bool Refuse(LocationInfo location, string problem)
    {
        _migration.Refuse(location, problem);

        return false;
    }

    private void Replace(EntityModel model, LocationInfo location) =>
        Database.Replace(_entity, model, Database.Touch(location));
}
