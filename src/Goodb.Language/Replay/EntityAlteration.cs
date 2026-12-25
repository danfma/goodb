using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary><c>alter entity</c>: the changes of its block, each applied as far as it fits.</summary>
internal sealed class EntityAlteration
{
    private readonly ReplayedMigration _migration;
    private readonly ReplayedEntity _entity;

    private EntityAlteration(ReplayedMigration migration, ReplayedEntity entity)
    {
        _migration = migration;
        _entity = entity;
    }

    private ReplayedDatabase Database => _migration.Database;

    private EntityModel Model => _entity.Model;

    public static bool Apply(ReplayedMigration migration, AlterEntity statement)
    {
        if (migration.Entity(statement.Entity) is not { } entity)
        {
            return false;
        }

        var alteration = new EntityAlteration(migration, entity);
        var applied = alteration.Retable(statement);

        foreach (var change in statement.Changes)
        {
            applied = alteration.Change(change) && applied;
        }

        return applied;
    }

    /// <summary>The <c>= value</c> of a member that was added, altered or restored.</summary>
    public static void Fill(
        ReplayedMigration migration,
        ReplayedEntity entity,
        MigrationMember member
    )
    {
        if (member.Fill is not GivenFill { Value: var value })
        {
            return;
        }

        if (member.Parsed is not ValueMember { Property: var property })
        {
            migration.ReferenceFills[(entity, member.Name)] = value;

            return;
        }

        if (FillProblem(entity.Name, property, value) is { } problem)
        {
            migration.Report(problem);
        }
    }

    /// <summary>What is wrong with a value for the rows of a member, by the rules of a <c>@default</c>.</summary>
    public static DiagnosticInfo? FillProblem(
        string entity,
        PropertyModel property,
        MemberDefault value
    )
    {
        if (!value.IsNow)
        {
            return ConstraintArguments.DefaultProblem(property, value);
        }

        return property.DslType == "DateTime"
            ? null
            : new DiagnosticInfo(
                DiagnosticDescriptors.InvalidDefault,
                value.Location,
                new EquatableArray<string>([
                    entity,
                    property.Name,
                    $"std::now() is a 'DateTime', and this is a '{property.DslType}'",
                ])
            );
    }

    /// <summary>
    /// The column that a reference leaves when it is kept, of the type that the key of its target has now; null once it
    /// is refused.
    /// </summary>
    public static KeptColumn? Kept(
        ReplayedMigration migration,
        ReplayedEntity entity,
        ReferenceModel reference,
        LocationInfo location
    )
    {
        if (migration.Reached(entity, reference, out var problem) is not { } target)
        {
            migration.Refuse(location, problem);

            return null;
        }

        if (EntityColumns.SingleKey(target.Model) is not { } key)
        {
            migration.Refuse(
                location,
                $"{entity.Name}.{reference.Name} refers to {target.Name}, which has no key of one member."
            );

            return null;
        }

        var unique = entity
            .Model.Constrained()
            .FirstOrDefault(x =>
                MemberDeclarations.IsUniqueOverAlone(x.Constraint, x.Owner, reference.Name)
            );

        var convention = migration.Database.Convention;

        return new KeptColumn(
            entity.Module.Name,
            entity.Name,
            reference.Name,
            EntityColumns.ForeignKeyColumn(reference, convention),
            key.DslType,
            Default: null,
            IsConcurrency: false,
            new KeptTarget(target.QualifiedName),
            unique.Constraint is null
                ? null
                : entity.Model.NameOf(unique.Constraint, unique.Owner, convention),
            migration.Label
        );
    }

    // The '@table' in front of 'alter entity', which restates the one there was.
    private bool Retable(AlterEntity statement)
    {
        if (statement.Table is null && statement.Schema is null)
        {
            return true;
        }

        if (RefuseKept(statement.Entity.Location))
        {
            return false;
        }

        Replace(
            Model with
            {
                NameOverride = statement.Table,
                SchemaOverride = statement.Schema,
            },
            statement.Location
        );

        return !EntityStatements.RefuseKeptTable(_migration, _entity, statement.Entity.Location);
    }

    private bool Change(MemberChange change) =>
        change switch
        {
            DropMember drop => Drop(drop),
            RemoveConstraintByName removal => RemoveByName(removal),
            _ when RefuseKept(change.Location) => false,
            AddMember add => Add(add),
            AlterMember alter => Alter(alter),
            RestoreMember restore => Restore(restore),
            RenameMember rename => Rename(rename),
            KeepMember keep => Keep(keep),
            AddEntityAnnotation added => Annotate(added),
            RemovePrimary removal => Remove(removal),
            RemoveUnique removal => Remove(removal),
            RemoveCheck removal => Remove(removal),
            RemoveTable removal => Remove(removal),
            _ => throw new System.NotSupportedException(change.GetType().Name),
        };

    private bool RefuseKept(LocationInfo location)
    {
        if (!_entity.IsKept)
        {
            return false;
        }

        Refuse(
            location,
            $"Entity '{_entity.Name}' is kept since {_entity.KeptSince}: it takes 'drop x;' and "
                + "'remove constraint \"…\";' alone."
        );

        return true;
    }

    private bool Add(AddMember change)
    {
        var (name, location) = (change.Member.Name, change.Location);

        if (Model.Has(name))
        {
            return Refuse(location, $"{_entity.Name} already has '{name}'{History(name)}.");
        }

        if (Database.Column(_entity, name) is { } kept)
        {
            return Refuse(
                location,
                $"{_entity.Name}.{name} is kept since {kept.Since}; write 'restore {name}: …;', or "
                    + $"'drop {name};' and then 'add'."
            );
        }

        var model = Model.With(change.Member.Parsed);
        var column = model.ColumnOf(name, Database.Convention);

        if (Model.MemberOfColumn(column, Database.Convention) is { } holder)
        {
            return Refuse(
                location,
                $"The column '{column}' of {_entity.Name}.{name} is that of '{holder}' at this point."
            );
        }

        if (RefuseKeptColumn(column, name, location))
        {
            return false;
        }

        Replace(model, location);
        _entity.Traces[name] = _migration.Trace(location, "added");
        Fill(_migration, _entity, change.Member);

        return true;
    }

    private bool Alter(AlterMember change)
    {
        var (name, location) = (change.Member.Name, change.Location);

        if (!Model.Has(name))
        {
            return RefuseMissing(name, location);
        }

        // The member is restated whole, with the 'unique' and the key that are over it alone.
        var model = Model
            .WithoutConstraints(
                (constraint, owner) =>
                    owner is null
                    && constraint.Kind is ConstraintKind.Unique or ConstraintKind.Primary
                    && constraint.Targets.Count == 1
                    && constraint.Targets[0] == name
            )
            .With(change.Member.Parsed);

        if (RefuseKeptColumn(model.ColumnOf(name, Database.Convention), name, location))
        {
            return false;
        }

        _migration.Bindings.Remove((_entity, name));
        _migration.ReferenceFills.Remove((_entity, name));
        Replace(model, location);
        Fill(_migration, _entity, change.Member);

        return true;
    }

    private bool Restore(RestoreMember change)
    {
        var (name, location) = (change.Member.Name, change.Location);

        if (Database.Column(_entity, name) is null)
        {
            return Model.Has(name)
                ? Refuse(
                    location,
                    $"{_entity.Name}.{name} is not kept; there is nothing to restore."
                )
                : RefuseMissing(name, location);
        }

        if (
            change.Member.Parsed is ReferenceMember { Reference: var reference }
            && _entity.DroppedTargets.TryGetValue(name, out var dropped)
            && dropped == reference.TargetEntity
        )
        {
            return Refuse(
                location,
                $"{_entity.Name}.{name} referred to a {dropped} that was dropped, and a new one is not it: restore "
                    + "the member with another type, or drop it."
            );
        }

        var model = Model.With(change.Member.Parsed);
        var column = model.ColumnOf(name, Database.Convention);

        if (Model.MemberOfColumn(column, Database.Convention) is { } holder)
        {
            return Refuse(
                location,
                $"The column '{column}' of {_entity.Name}.{name} is that of '{holder}' at this point."
            );
        }

        if (RefuseKeptColumn(column, name, location))
        {
            return false;
        }

        Database.RemoveColumn(_entity, name, Database.Touch(location));
        Replace(model, location);
        _entity.Traces[name] = _migration.Trace(location, "restored");
        Fill(_migration, _entity, change.Member);

        return true;
    }

    private bool Rename(RenameMember change)
    {
        var (from, to, location) = (change.From.Name, change.To.Name, change.Location);

        if (!Model.Has(from))
        {
            return RefuseMissing(from, location);
        }

        if (Model.Has(to))
        {
            return Refuse(location, $"{_entity.Name} already has '{to}'{History(to)}.");
        }

        if (Database.Column(_entity, to) is { } kept)
        {
            return Refuse(
                location,
                $"{_entity.Name}.{to} has a column that is kept since {kept.Since}; drop it first."
            );
        }

        var model = Model.Renamed(from, to);

        if (RefuseKeptColumn(model.ColumnOf(to, Database.Convention), to, location))
        {
            return false;
        }

        Rekey(_migration.Bindings, from, to);
        Rekey(_migration.ReferenceFills, from, to);
        Replace(model, location);
        _entity.Traces[from] = _migration.Trace(location, "renamed");
        _entity.Traces[to] = _migration.Trace(location, "named");

        return true;
    }

    private bool Keep(KeepMember change)
    {
        var (name, location) = (change.Member.Name, change.Location);

        if (!Model.Has(name))
        {
            return RefuseMissing(name, location);
        }

        if (IsOfTheKey(name))
        {
            return Refuse(
                location,
                $"{_entity.Name}.{name} is part of the primary key and cannot be kept: its column cannot be "
                    + "nullable. A change of key is written with 'declare'."
            );
        }

        if (KeptColumnOf(name, location) is not { } column)
        {
            return false;
        }

        _migration.Bindings.Remove((_entity, name));
        _migration.ReferenceFills.Remove((_entity, name));
        Database.AddColumn(_entity, column, Database.Touch(location));
        Replace(Without(name), location);
        _entity.Traces[name] = _migration.Trace(location, "kept");

        return true;
    }

    private bool Drop(DropMember change)
    {
        var (name, location) = (change.Member.Name, change.Location);

        if (Database.Column(_entity, name) is not null)
        {
            Database.RemoveColumn(_entity, name, Database.Touch(location));
        }
        else if (!Model.Has(name))
        {
            return RefuseMissing(name, location);
        }
        else if (IsOfTheKey(name) && !_migration.IsDeclared)
        {
            return Refuse(
                location,
                $"{_entity.Name}.{name} is part of the primary key; a change of key is written with 'declare'."
            );
        }
        else
        {
            _migration.Bindings.Remove((_entity, name));
            _migration.ReferenceFills.Remove((_entity, name));
            _entity.Kept?.References.RemoveAll(x => x.Member == name);
            Replace(Without(name), location);
        }

        _entity.Traces[name] = _migration.Trace(location, "dropped");

        return true;
    }

    private bool Annotate(AddEntityAnnotation change)
    {
        Replace(Model.WithConstraint(change.Constraint), change.Location);

        return true;
    }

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
            .Select(x => Model.NameOf(x.Constraint, x.Owner, Database.Convention))
            .Distinct(System.StringComparer.Ordinal)
            .ToList();

        if (names.Count > 1)
        {
            return Refuse(
                change.Location,
                $"{_entity.Name} has two '@unique({string.Join(", ", members)})', \"{string.Join("\" and \"", names)}\"; "
                    + "say which with 'name:'."
            );
        }

        if (names.Count == 1)
        {
            Replace(Model.WithoutConstraints(Matches), change.Location);

            return true;
        }

        // The one that a kept column keeps.
        if (
            members.Count == 1
            && Database.Column(_entity, members[0]) is { Unique: { } unique } column
            && (change.Name is null || change.Name == unique)
        )
        {
            Database.ChangeColumn(
                _entity,
                column with
                {
                    Unique = null,
                },
                Database.Touch(change.Location)
            );

            return true;
        }

        return Refuse(
            change.Location,
            $"{_entity.Name} has no '@unique({string.Join(", ", members)})'"
                + (change.Name is null ? "." : $" named \"{change.Name}\".")
        );
    }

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
                constraint.Kind == ConstraintKind.Check && IsNamed(constraint, owner, change.Name),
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

    // "If it is there": a name that the model does not hold changes nothing here.
    private bool RemoveByName(RemoveConstraintByName change)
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
            if (
                column.Unique is { } unique
                && MemberDeclarations.IsSameName(unique, name)
                && _entity.KeptMembers.ContainsKey(column.Member)
            )
            {
                Database.ChangeColumn(
                    _entity,
                    column with
                    {
                        Unique = null,
                    },
                    Database.Touch(change.Location)
                );
            }
        }

        if (matched.Count > 0)
        {
            Replace(Model.WithoutConstraints(Matches), change.Location);
        }

        return true;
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
        MemberDeclarations.IsSameName(Model.NameOf(constraint, owner, Database.Convention), name);

    private string? ForeignKeyNamed(string name) =>
        ForeignKeys
            .Named(Model, Database.Convention)
            .FirstOrDefault(x => MemberDeclarations.IsSameName(x.Name, name))
            .Member;

    private bool IsOfTheKey(string member) => EntityColumns.KeyMemberNames(Model).Contains(member);

    // Without the member, and without every rule that names it.
    private EntityModel Without(string member) =>
        Model
            .WithoutMember(member)
            .WithoutConstraints((constraint, _) => MemberDeclarations.Names(constraint, member));

    private KeptColumn? KeptColumnOf(string name, LocationInfo location)
    {
        if (Model.References.FirstOrDefault(x => x.Name == name) is { } reference)
        {
            return Kept(_migration, _entity, reference, location);
        }

        var property = Model.Properties.First(x => x.Name == name);

        var unique = Model
            .Constrained()
            .FirstOrDefault(x => MemberDeclarations.IsUniqueOverAlone(x.Constraint, x.Owner, name));

        return new KeptColumn(
            _entity.Module.Name,
            _entity.Name,
            name,
            EntityColumns.ValueColumn(property, Database.Convention),
            property.DslType,
            property.Default,
            property.IsConcurrency,
            Target: null,
            unique.Constraint is null
                ? null
                : Model.NameOf(unique.Constraint, unique.Owner, Database.Convention),
            _migration.Label
        );
    }

    private bool RefuseKeptColumn(string column, string member, LocationInfo location)
    {
        var kept = Database
            .ColumnsOf(_entity)
            .FirstOrDefault(x =>
                x.Member != member && MemberDeclarations.IsSameName(x.Column, column)
            );

        if (kept is null)
        {
            return false;
        }

        Refuse(
            location,
            $"The column '{column}' of {_entity.Name}.{member} is kept, for '{kept.Member}', since {kept.Since}; "
                + $"write 'restore', or 'drop {kept.Member};' first."
        );

        return true;
    }

    private bool RefuseMissing(string member, LocationInfo location) =>
        Refuse(
            location,
            Database.Column(_entity, member) is { } kept
                ? $"{_entity.Name}.{member} is kept since {kept.Since}; write 'restore' first."
                : $"{_entity.Name} has no member '{member}'{History(member)}."
        );

    private string History(string member) =>
        _entity.Traces.TryGetValue(member, out var trace) ? $"; {trace}" : string.Empty;

    private bool Refuse(LocationInfo location, string problem)
    {
        _migration.Refuse(location, problem);

        return false;
    }

    private void Replace(EntityModel model, LocationInfo location) =>
        Database.Replace(_entity, model, Database.Touch(location));

    private void Rekey<T>(
        Dictionary<(ReplayedEntity Owner, string Member), T> byMember,
        string from,
        string to
    )
    {
        if (byMember.TryGetValue((_entity, from), out var value))
        {
            byMember.Remove((_entity, from));
            byMember[(_entity, to)] = value;
        }
    }
}
