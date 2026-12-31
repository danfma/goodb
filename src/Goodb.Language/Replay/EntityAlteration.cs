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
    private readonly StatementKeyNames _keyNames;

    private EntityAlteration(
        ReplayedMigration migration,
        ReplayedEntity entity,
        AlterEntity statement
    )
    {
        _migration = migration;
        _entity = entity;
        _keyNames = new StatementKeyNames(migration, entity, statement);
    }

    private ReplayedDatabase Database => _migration.Database;

    private EntityModel Model => _entity.Model;

    private ConstraintRemoval Removal => new(_migration, _entity);

    private TableCollectionAlteration Collections => new(_migration, _entity);

    private MemberConversions Conversions => new(_migration, _entity);

    /// <summary>Applies the changes, telling <paramref name="log"/> of each one that fits.</summary>
    public static bool Apply(ReplayedMigration migration, AlterEntity statement, StepLog? log)
    {
        if (migration.Entity(statement.Entity) is not { } entity)
        {
            return false;
        }

        var alteration = new EntityAlteration(migration, entity, statement);
        var restates = statement.Table is not null || statement.Schema is not null;
        var applied = !restates || alteration.Retable(statement);

        if (restates && applied)
        {
            log?.Retabled();
        }

        foreach (var change in statement.Changes)
        {
            if (alteration.Change(change))
            {
                log?.Changed(change);
            }
            else
            {
                applied = false;
            }

            // One change may take away the part that another one of the same block has renamed.
            migration.Database.HoldPartColumns();
        }

        return !alteration._keyNames.RefuseRestores()
            && applied
            && !alteration.RefuseRolesAlone(statement);
    }

    // The SQL of the statement runs where it stands, so the general policy has to be there when it ends, and not only at
    // the end of the file (065). Within it one may take the place of another.
    private bool RefuseRolesAlone(AlterEntity statement) =>
        statement.Changes.OfType<RemovePolicy>().LastOrDefault() is { } removal
        && RefuseSessionReads(Model, removal.Location);

    // The '@table' in front of 'alter entity', which restates the one there was.
    private bool Retable(AlterEntity statement)
    {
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
            AlterMember alter when IsOfACollectionTable(alter) => !RefuseKept(change.Location)
                && Collections.Alter(alter),
            RenameMember rename when Model.HasTableCollection(rename.From.Name) => !RefuseKept(
                change.Location
            ) && Collections.Rename(rename),
            KeepMember keep when Model.HasTableCollection(keep.Member.Name) => Refuse(
                change.Location,
                $"{_entity.Name}.{keep.Member.Name} has a table of its own, which is not kept; write "
                    + $"'drop {keep.Member.Name}' for the table and its rows to go."
            ),
            DropMember drop => Drop(drop),
            RemoveConstraintByName removal => Removal.Apply(removal),
            _ when RefuseKept(change.Location) => false,
            AddMember { Member.Parsed: TableCollectionMember } add => AddCollection(add),
            AddMember add => Add(add),
            AlterMember alter => Alter(alter),
            RestoreMember restore => Restore(restore),
            RenameMember rename => Rename(rename),
            KeepMember keep => Keep(keep),
            AddEntityAnnotation added => Annotate(added),
            AddIndex added => Index(added),
            RemoveIndex removed => Unindex(removed),
            AddPolicy added => Guard(added),
            RemovePolicy removed => Unguard(removed),
            _ => Removal.Apply(change),
        };

    // Whether the member has a table of its own, or is written to have one.
    private bool IsOfACollectionTable(AlterMember change) =>
        Model.Has(change.Member.Name)
        && (
            change.Member.Parsed is TableCollectionMember
            || Model.HasTableCollection(change.Member.Name)
        );

    private bool RefuseKept(LocationInfo location)
    {
        if (!_entity.IsKept)
        {
            return false;
        }

        Refuse(
            location,
            $"Entity '{_entity.Name}' is kept since {_entity.KeptSince}: it takes 'drop x' and "
                + "'remove constraint \"…\"' alone."
        );

        return true;
    }

    // A collection with a table of its own brings no column to the table of its owner (048).
    private bool AddCollection(AddMember change)
    {
        var (name, location) = (change.Member.Name, change.Location);

        if (Model.Has(name) || Database.Column(_entity, name) is not null)
        {
            return Refuse(location, $"{_entity.Name} already has '{name}'{History(name)}.");
        }

        Replace(Model.With(change.Member.Parsed), location);
        _entity.Traces[name] = _migration.Trace(location, "added");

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
                $"{_entity.Name}.{name} is kept since {kept.Since}; write 'restore {name}: …', or "
                    + $"'drop {name}' and then 'add'."
            );
        }

        var model = Model.With(change.Member.Parsed).WithIndexes(change.Member.Parsed.Indexes);
        var columns = ColumnsOf(model, name);

        if (
            RefuseHeld(Model, columns, name, location)
            || RefuseKeptColumns(columns, name, location)
            || RefuseSessionReads(model, location)
        )
        {
            return false;
        }

        Replace(model, location);
        _entity.Traces[name] = _migration.Trace(location, "added");
        ExistingRowFills.Apply(_migration, _entity, change.Member);

        return true;
    }

    private bool Alter(AlterMember change)
    {
        var (name, location) = (change.Member.Name, change.Location);

        if (!Model.Has(name))
        {
            return RefuseMissing(name, location);
        }

        if (RefuseRestatedIndex(change.Member, location))
        {
            return false;
        }

        // The member is restated whole, with the 'unique' and the key that are over it alone.
        var stripped = Model.WithoutConstraints(
            (constraint, owner) =>
                owner is null
                && constraint.Kind is ConstraintKind.Unique or ConstraintKind.Primary
                && constraint.Targets.Count == 1
                && PartName.MemberOf(constraint.Targets[0]) == name
        );

        var restated = stripped.With(change.Member.Parsed);
        var conversion = Conversions.Of(restated, name);

        // What stays over the member is followed before the member is there with rules of its own.
        var model = conversion is null
            ? restated
            : conversion.Follow(stripped).With(change.Member.Parsed);

        if (RefuseKeptColumns(ColumnsOf(model, name), name, location))
        {
            return false;
        }

        if (
            Conversions.Refuse(conversion, model, name, location)
            || RefuseOtherKey(conversion, model, name, location)
            || RefuseNarrowing(name, TypeOfColumn(name), TypeOfColumn(model, name), location)
            || RefuseColumnType(
                name,
                TypeOfColumn(model, name),
                ColumnTypeOf(name),
                ColumnTypeOf(model, name),
                location
            )
            || RefuseSmallerSize(name, TypeOfColumn(name), SizeOf(name), model, location)
            || RefuseSessionReads(model, location)
        )
        {
            return false;
        }

        _keyNames.BeforeRename();

        // A name that an entity of the module has is read anew; without one, the member means what it did.
        if (
            change.Member.Parsed is ReferenceMember { Reference: var written }
            && Database.References.Named(_entity, written.TargetEntity) is not null
        )
        {
            Database.ReleaseReference(_entity, name);
        }

        var waitsForKey = WaitsForKey(model, name);

        var wasValue = _migration.LaterKeys.TryGetValue((_entity, name), out var waiting)
            ? waiting.WasValue
            : !IsReference(Model, name);

        _migration.Forget(_entity, name);

        if (waitsForKey)
        {
            _migration.LaterKeys[(_entity, name)] = new LaterKey(location, wasValue);
        }

        Replace(model, location);

        if (conversion is not null)
        {
            Conversions.FollowParts(conversion, location);
        }

        ExistingRowFills.Apply(_migration, _entity, change.Member);

        return true;
    }

    private bool Restore(RestoreMember change)
    {
        var (name, location) = (change.Member.Name, change.Location);
        Database.NameKeyParts();

        if (RefuseRestatedIndex(change.Member, location))
        {
            return false;
        }

        if (Database.Column(_entity, name) is not { } kept)
        {
            return Model.Has(name)
                ? Refuse(
                    location,
                    $"{_entity.Name}.{name} is not kept; there is nothing to restore."
                )
                : RefuseMissing(name, location);
        }

        var target = kept.Target?.Entity is { } qualified
            ? Database.Find(QualifiedEntityName.Parse(qualified))
            : null;

        var model = Model.With(change.Member.Parsed);

        if (RefuseRestoring(change, kept, target, model) || RefuseSessionReads(model, location))
        {
            return false;
        }

        Database.RemoveColumn(_entity, name, Database.Touch(location));
        Replace(model, location);

        if (!_migration.IsDeclared && kept.Target is null && IsReference(model, name))
        {
            _migration.LaterKeys[(_entity, name)] = new LaterKey(location, WasValue: false);
        }

        if (
            target is not null
            && change.Member.Parsed is ReferenceMember { Reference: var reference }
            && IsNameOf(target, reference.TargetEntity)
        )
        {
            Database.BindReference(_entity, name, target);
            _keyNames.Restored(reference, location);
        }

        _entity.Traces[name] = _migration.Trace(location, "restored");
        ExistingRowFills.Apply(_migration, _entity, change.Member);

        return true;
    }

    // What a kept column cannot come back as: a member on a taken column, or a reference to another entity, unless a
    // 'declare' says that the statements beside it changed the rows.
    private bool RefuseRestoring(
        RestoreMember change,
        KeptColumn kept,
        ReplayedEntity? target,
        EntityModel restored
    )
    {
        var (name, location) = (change.Member.Name, change.Location);

        if (
            !_migration.IsDeclared
            && change.Member.Parsed is ReferenceMember { Reference: var reference }
            && kept.Target is not null
            && ProblemOfRestoring(kept, target, reference.TargetEntity) is { } problem
        )
        {
            Refuse(location, problem);

            return true;
        }

        var columns = ColumnsOf(restored, name);

        return RefuseHeld(Model, columns, name, location)
            || RefuseKeptColumns(columns, name, location)
            || RefuseRestoringColumns(kept, restored, name, location);
    }

    // Each kept column takes the type of the part of the key that it comes back to, as 'alter' would.
    private bool RefuseRestoringColumns(
        KeptColumn kept,
        EntityModel restored,
        string name,
        LocationInfo location
    )
    {
        // The 'run' of a 'declare' makes the columns those of the member, whatever they were.
        if (_migration.IsDeclared)
        {
            return false;
        }

        var reference = EntityColumns.ToOne(restored).FirstOrDefault(x => x.Name == name);

        var columns = reference is not null
            ? Database
                .References.TargetsOf(_entity, restored)
                .ColumnsOf(restored, reference, Database.Convention)
                .Own()
            : [];

        if (reference is not null && (reference.IsAllShared || columns.Count == 0))
        {
            Refuse(
                location,
                $"{_entity.Name}.{name} shares every part of its key and has no column of its own to restore; "
                    + "drop the member and add it."
            );

            return true;
        }

        var parts = kept.Parts.ToList();

        if (!kept.IsOfAKey && columns.Count <= 1)
        {
            return RefuseNarrowing(name, kept.Type, TypeOfColumn(restored, name), location)
                || RefuseColumnType(
                    name,
                    TypeOfColumn(restored, name),
                    kept.ColumnType,
                    ColumnTypeOf(restored, name),
                    location
                )
                || RefuseSmallerSize(name, kept.Type, kept.Size, restored, location);
        }

        if (KeptColumns.RefuseOtherParts(_migration, kept, location, "drop the member and add it"))
        {
            return true;
        }

        var isSameKey =
            parts.Count == columns.Count
            && columns.All(x => parts.Any(y => y.Referenced == x.Referenced));

        if (!isSameKey)
        {
            Refuse(
                location,
                $"{_entity.Name}.{name} was kept with the columns "
                    + $"{string.Join(", ", parts.Select(x => $"'{x.Column}'"))}, which are not those of the member; "
                    + "drop the member and add it."
            );

            return true;
        }

        return columns.Any(x =>
        {
            var was = parts.First(y => y.Referenced == x.Referenced);

            return RefuseNarrowing(name, was.Type, x.DslType, location)
                || RefuseColumnType(name, x.DslType, was.ColumnType, x.ColumnType, location);
        });
    }

    // Outside 'declare', a column takes a type that holds every value it has (031, "Members"). A reference to an entity
    // that is not there yet, or that has no key of one member, has no type to hold to.
    private bool RefuseNarrowing(string name, string? from, string? to, LocationInfo location)
    {
        if (_migration.IsDeclared || from is null || to is null || TypeWidening.Allows(from, to))
        {
            return false;
        }

        Refuse(
            location,
            $"{_entity.Name}.{name} does not widen from {from} to {to}; write it with 'declare'."
        );

        return true;
    }

    // Outside 'declare', the column takes another type only when that refuses and loses no value (044).
    private bool RefuseColumnType(
        string name,
        string? type,
        DatabaseColumnType? from,
        DatabaseColumnType? to,
        LocationInfo location
    )
    {
        if (_migration.IsDeclared || type is null || ColumnTypeChange.Allows(type, from, to))
        {
            return false;
        }

        _migration.RefuseColumnType(
            $"{_entity.Name}.{name}",
            ColumnTypeChange.Named(type, from),
            ColumnTypeChange.Named(type, to),
            location
        );

        return true;
    }

    // Outside 'declare', a member takes no smaller size than it had, nor a first one (079). The column type does not
    // say it where an annotation replaces the size, and SQLite holds the size all the same.
    private bool RefuseSmallerSize(
        string name,
        string? type,
        TypeSize? from,
        EntityModel model,
        LocationInfo location
    )
    {
        var to = SizeOf(model, name);

        if (_migration.IsDeclared || type is null || TypeSize.Holds(to, from))
        {
            return false;
        }

        _migration.RefuseColumnType(
            $"{_entity.Name}.{name}",
            $"{type}{from}",
            $"{TypeOfColumn(model, name)}{to}",
            location
        );

        return true;
    }

    // Outside 'declare', a member is not held by other columns than it was: those of a key of several stay with the
    // entity whose key it is, for nothing says what the columns of another one would hold (040). A value and a relation
    // with one column of its own have the same one (086).
    private bool RefuseOtherKey(
        MemberConversion? conversion,
        EntityModel model,
        string name,
        LocationInfo location
    )
    {
        var from = Database.References.TargetOf(_entity, name);
        var to = WrittenTarget(model, name);
        var fromRef = Model.References.FirstOrDefault(x => x.Name == name);
        var toRef = model.References.FirstOrDefault(x => x.Name == name);

        if (
            _migration.IsDeclared
            || conversion is not null
            || (
                !HasCompositeKey(from)
                && !HasCompositeKey(to)
                && fromRef?.HasExplicitKey != true
                && toRef?.HasExplicitKey != true
            )
        )
        {
            return false;
        }

        if (from == to && !IsOfLaterEntity(model, name) && HoldsWhatItDid(model, name))
        {
            return false;
        }

        // Of a reference to an entity that is not there yet, the columns are not known.
        if (from is null && IsReference(Model, name) || to is null && IsReference(model, name))
        {
            return false;
        }

        if (!IsReference(Model, name) && toRef is { HasExplicitKey: true })
        {
            _migration.RefuseSeveralColumns(_entity, name, location);
        }
        else
        {
            _migration.RefuseOtherColumns(_entity, name, location);
        }

        return true;
    }

    // Whether the member has a column for the same parts of the key as before: one that it starts to share is held by the
    // owner, and one that it no longer shares would have no value. What cannot be shared yet is told at the end.
    private bool HoldsWhatItDid(EntityModel model, string name)
    {
        var reference = model.References.FirstOrDefault(x => x.Name == name);
        var targets = Database.References.TargetsOf(_entity, model);

        return reference is null
            || targets.SharedProblemOf(model, reference, Database.Convention)
                is { HoldsColumns: false }
            || OwnParts(Model, name).SetEquals(OwnParts(model, name));
    }

    private HashSet<string> OwnParts(EntityModel model, string name) =>
        model.References.FirstOrDefault(x => x.Name == name) is { } reference
            ?
            [
                .. Database
                    .References.TargetsOf(_entity, model)
                    .ColumnsOf(model, reference, Database.Convention)
                    .Own()
                    .Select(x => x.Referenced),
            ]
            : [];

    // Whether only the key of what comes later says if the member is held by other columns: it had a column of its own,
    // or already waits for one.
    private bool WaitsForKey(EntityModel model, string name)
    {
        if (_migration.IsDeclared)
        {
            return false;
        }

        if (_migration.LaterKeys.ContainsKey((_entity, name)))
        {
            return IsReference(model, name);
        }

        return IsOfLaterEntity(model, name)
            && (
                Database.References.TargetOf(_entity, name) is not null || !IsReference(Model, name)
            );
    }

    // Whether a reference is written with another name than it had, of no entity that is there: one that comes later.
    private bool IsOfLaterEntity(EntityModel model, string name) =>
        model.References.FirstOrDefault(x => x.Name == name) is { TargetEntity: var written }
        && Database.References.Named(_entity, written) is null
        && !(
            Database.References.TargetOf(_entity, name) is { } target
            && Database.References.Means(_entity, written, target)
        )
        && Model.References.All(x => x.Name != name || x.TargetEntity != written);

    private static bool HasCompositeKey(ReplayedEntity? target) =>
        target is not null && EntityColumns.HasCompositeKey(target.Model);

    private static bool IsReference(EntityModel model, string name) =>
        model.References.Any(x => x.Name == name);

    // The type of the column that a member of the entity has now: of a reference, that of its own column.
    private string? TypeOfColumn(string name) =>
        Database.References.TargetOf(_entity, name) is { } target
            ? ColumnOfReference(Model, name, target)?.DslType
            : TypeOfColumn(Model, name);

    private DatabaseColumnType? ColumnTypeOf(string name) =>
        Database.References.TargetOf(_entity, name) is { } target
            ? ColumnOfReference(Model, name, target)?.ColumnType
            : ColumnTypeOf(Model, name);

    // That of a reference is the size of its own column in the key it holds.
    private TypeSize? SizeOf(string name) =>
        Database.References.TargetOf(_entity, name) is { } target
            ? ColumnOfReference(Model, name, target)?.Size
            : SizeOf(Model, name);

    private TypeSize? SizeOf(EntityModel model, string name) =>
        model.Properties.FirstOrDefault(x => x.Name == name) is { } property
            ? property.Size
            : ColumnOfReference(model, name, WrittenTarget(model, name))?.Size;

    private DatabaseColumnType? ColumnTypeOf(EntityModel model, string name) =>
        model.Properties.FirstOrDefault(x => x.Name == name) is { } property
            ? property.ColumnType
            : ColumnOfReference(model, name, WrittenTarget(model, name))?.ColumnType;

    // And of a member as it is written, which means the entity of the name it has.
    private string? TypeOfColumn(EntityModel model, string name) =>
        model.Properties.FirstOrDefault(x => x.Name == name) is { } property
            ? property.DslType
            : ColumnOfReference(model, name, WrittenTarget(model, name))?.DslType;

    // The column of a reference to 'target': that of its primary key, or with 'by (…)' the one column of its own. Null
    // where nothing says what it is: no target, several columns, or 'by (…)' of an entity that comes later.
    private (string DslType, TypeSize? Size, DatabaseColumnType? ColumnType)? ColumnOfReference(
        EntityModel model,
        string name,
        ReplayedEntity? target
    )
    {
        if (
            model.References.FirstOrDefault(x => x.Name == name) is not { } reference
            || target is null
        )
        {
            return null;
        }

        if (!reference.HasExplicitKey)
        {
            return EntityColumns.SingleKey(target.Model) is { } key
                ? (key.DslType, key.Size, key.ColumnType)
                : null;
        }

        if (IsOfLaterEntity(model, name))
        {
            return null;
        }

        // The target may have another name than the one that is written, which it was given since.
        var meant = reference with
        {
            TargetEntity = $"{target.Module.Name}.{target.Name}",
        };

        var written = model with
        {
            References = new EquatableArray<ReferenceModel>([
                .. model.References.Select(x => x.Name == name ? meant : x),
            ]),
        };

        var own = Database
            .References.TargetsOf(_entity, written)
            .ColumnsOf(written, meant, Database.Convention)
            .Own();

        return own.Count == 1 ? (own[0].DslType, own[0].Size, own[0].ColumnType) : null;
    }

    // The entity that a reference means as it is written: that of the name in the module, else the one it meant.
    private ReplayedEntity? WrittenTarget(EntityModel model, string name) =>
        model.References.FirstOrDefault(x => x.Name == name) is not { TargetEntity: var written }
            ? null
            : Database.References.Named(_entity, written)
                ?? Database.References.TargetOf(_entity, name);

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

        if (
            RefuseKeptColumns(ColumnsOf(model, to), to, location)
            || RefuseSessionReads(model, location)
        )
        {
            return false;
        }

        _keyNames.BeforeRename();
        Database.RenameReference(_entity, from, to);
        Rekey(_migration.ReferenceFills, from, to);
        Rekey(_migration.LaterKeys, from, to);
        Replace(model, location);
        RenameShared(from, to, location);
        Database.RenameKeyMember(_entity, from, to);
        _keyNames.Renamed(from, to);
        _entity.Traces[from] = _migration.Trace(location, "renamed");
        _entity.Traces[to] = _migration.Trace(location, "named");

        return true;
    }

    // Those that name the member as a part of what they refer to go on naming it.
    private void RenameShared(string from, string to, LocationInfo location)
    {
        foreach (var (owner, member) in Database.References.Of(_entity))
        {
            var renamed = owner.Model.WithPartRenamed(member, from, to);

            if (renamed != owner.Model)
            {
                Database.Replace(owner, renamed, Database.Touch(location));
            }

            Database.RenameKeptPart(owner, member, from, to);
        }
    }

    private bool Keep(KeepMember change)
    {
        var (name, location) = (change.Member.Name, change.Location);

        if (!Model.Has(name))
        {
            return RefuseMissing(name, location);
        }

        if (
            EntityColumns.ToOne(Model).FirstOrDefault(x => x.Name == name) is { } keptReference
            && (
                keptReference.IsAllShared
                || Database
                    .References.TargetsOf(_entity, Model)
                    .ColumnsOf(Model, keptReference, Database.Convention)
                    .Own()
                    .Count == 0
            )
        )
        {
            return Refuse(location, KeptColumns.NoOwnColumnsToKeepMessage(_entity.Name, name));
        }

        if (
            Model.References.FirstOrDefault(x => x.Name == name) is { } shared
            && KeptColumns.RefuseUnheldShare(_migration, _entity, shared, location, $"keep {name}")
        )
        {
            return false;
        }

        if (IsOfTheKey(name))
        {
            return Refuse(
                location,
                $"{_entity.Name}.{name} is part of the primary key and cannot be kept: its column cannot be "
                    + "nullable. A change of key is written with 'declare'."
            );
        }

        if (
            RefuseSessionReads(Without(name), location)
            || _migration.RefuseForEach(ProblemsOfKeeping(name), _entity.Touched.Location!)
        )
        {
            return false;
        }

        if (_keyNames.RefuseKeep(name, location))
        {
            return false;
        }

        if (KeptColumns.Of(_migration, _entity, name, location) is not { } column)
        {
            return false;
        }

        if (RefuseHeld(Without(name), [.. column.Parts.Select(x => x.Column)], name, location))
        {
            return false;
        }

        _migration.Forget(_entity, name);
        Database.AddColumn(_entity, column, Database.Touch(location));
        Replace(Without(name), location);
        _keyNames.Left(name);
        _migration.LeftMembers[(_entity, name)] = location;
        _entity.Traces[name] = _migration.Trace(location, "kept");

        return true;
    }

    private List<DiagnosticInfo> ProblemsOfKeeping(string name) =>
        Model.Properties.FirstOrDefault(x => x.Name == name) is { } property
            ? DeclarationRules.ProblemsOfKept(
                Model,
                property,
                Database.Convention,
                _entity.Module.SessionValues,
                Database.Target
            )
            : DeclarationRules.ProblemsOfKept(
                Model,
                Model.References.First(x => x.Name == name),
                Database.Convention,
                Database.Target
            );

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
        else if (RefuseSessionReads(Without(name), location))
        {
            return false;
        }
        else
        {
            _migration.Forget(_entity, name);
            Database.DropKeptReference(_entity, name);
            Replace(Without(name), location);
        }

        Database.DropKeyMember(_entity, name);
        _keyNames.Left(name);
        _migration.LeftMembers[(_entity, name)] = location;
        _entity.Traces[name] = _migration.Trace(location, "dropped");

        return true;
    }

    private bool Annotate(AddEntityAnnotation change)
    {
        // Its SQL runs where it stands, whatever a later statement takes away, so the end of the file is too late.
        if (
            _migration.RefuseForEach(
                [.. TableShapeRules.RepeatedTargets(change.Constraint)],
                change.Location
            )
        )
        {
            return false;
        }

        Replace(Model.WithConstraint(change.Constraint), change.Location);

        return true;
    }

    private bool Index(AddIndex change)
    {
        Replace(Model.WithIndexes([change.Index]), change.Location);

        return true;
    }

    // By the name it has in the database, which is how a written one and a derived one are told alike.
    private bool Unindex(RemoveIndex change)
    {
        var targets = Database.References.TargetsOf(_entity, Model);
        var table = Database.TableOf(_entity).Name;

        bool IsNamed(IndexModel index) =>
            IndexDefinitions.NameOf(Model, index, table, targets, Database.Convention)
            == change.Name;

        var removed = new HashSet<IndexModel>(Model.Indexes.Where(IsNamed));

        if (removed.Count == 0)
        {
            return Refuse(change.Location, $"{_entity.Name} has no index named '{change.Name}'.");
        }

        Replace(Model.WithoutIndexes(removed.Contains), change.Location);

        return true;
    }

    // An index is of the entity, and stays or goes by statements of its own.
    private bool RefuseRestatedIndex(MigrationMember member, LocationInfo location)
    {
        if (member.Parsed.Indexes.Count == 0)
        {
            return false;
        }

        Refuse(
            location,
            $"An index is added by 'add index(…)', and '{member.Name}' is restated without it."
        );

        return true;
    }

    private bool Guard(AddPolicy change)
    {
        var model = Model with
        {
            Policies = new EquatableArray<PolicyModel>([.. Model.Policies, change.Policy]),
        };

        if (RefuseSessionReads(model, change.Location))
        {
            return false;
        }

        Replace(model, change.Location);

        return true;
    }

    // By what it says, since a policy has no name of its own.
    private bool Unguard(RemovePolicy change)
    {
        var removed = change.Policy;

        var found = Model.Policies.FirstOrDefault(x => x.IsSameAs(removed));

        if (found is null)
        {
            return Refuse(change.Location, $"{_entity.Name} has no such policy to remove.");
        }

        var left = Model.Policies.ToList();
        left.Remove(found);

        Replace(
            Model with
            {
                Policies = new EquatableArray<PolicyModel>([.. left]),
            },
            change.Location
        );

        return true;
    }

    // A policy or a session default that the entity as changed could not be made with.
    private bool RefuseSessionReads(EntityModel model, LocationInfo location) =>
        _migration.RefuseForEach(
            SessionRules.ProblemsOf(
                model,
                Database.References.TargetsOf(_entity, model),
                Database.Convention,
                _entity.Module.SessionValues,
                Database.Target
            ),
            location
        );

    private bool IsOfTheKey(string member) => EntityColumns.KeyMemberNames(Model).Contains(member);

    // Without the member, and without every rule that names it.
    private EntityModel Without(string member) =>
        Model
            .WithoutMember(member)
            .WithoutConstraints((constraint, _) => MemberDeclarations.Names(constraint, member))
            .WithoutIndexes(x => x.NamedMembers.Contains(member));

    private IReadOnlyList<string> ColumnsOf(EntityModel model, string member) =>
        model.ColumnsOf(member, Database.References.TargetsOf(_entity, model), Database.Convention);

    // Whether another member of the model has one of the columns, which it says.
    private bool RefuseHeld(
        EntityModel model,
        IReadOnlyList<string> columns,
        string member,
        LocationInfo location
    )
    {
        var (holder, column) = model.HolderOf(
            columns,
            Database.References.TargetsOf(_entity, model),
            Database.Convention,
            Database.Target
        );

        if (holder is null)
        {
            return false;
        }

        Refuse(
            location,
            $"The column '{column}' of {_entity.Name}.{member} is that of '{holder}' at this point."
        );

        return true;
    }

    private bool RefuseKeptColumns(
        IReadOnlyList<string> columns,
        string member,
        LocationInfo location
    )
    {
        var held = Database
            .ColumnsOf(_entity)
            .Where(x => x.Member != member)
            .SelectMany(x => x.Parts.Select(part => (Kept: x, part.Column)))
            .Select(x =>
                (
                    x.Kept,
                    Column: columns.FirstOrDefault(y =>
                        MemberDeclarations.IsSameColumn(x.Column, y, Database.Target)
                    )
                )
            )
            .FirstOrDefault(x => x.Column is not null);

        if (held.Kept is not { } kept)
        {
            return false;
        }

        Refuse(
            location,
            $"The column '{held.Column}' of {_entity.Name}.{member} is kept, for '{kept.Member}', since "
                + $"{kept.Since}; write 'restore', or 'drop {kept.Member}' first."
        );

        return true;
    }

    // The rows of a kept reference are those of its target, and of no other entity, whatever the name is.
    private string? ProblemOfRestoring(KeptColumn kept, ReplayedEntity? target, string written)
    {
        var member = $"{_entity.Name}.{kept.Member}";

        if (target is null)
        {
            return $"{member} referred to a {kept.Target!.Name} that was dropped, and no other entity is it: restore "
                + "the member with a value type, or drop it. A change of its rows is written with 'declare'.";
        }

        return IsNameOf(target, written)
            ? null
            : $"{member} is a kept reference to {target.QualifiedName}, which '{written}' is not; write "
                + $"'restore {kept.Member}: {target.Name}…', or drop the member. A change of its rows is written with "
                + "'declare'.";
    }

    // Whether a name written in this module means the entity, and not another one that has it here.
    private bool IsNameOf(ReplayedEntity target, string written) =>
        Database.References.Means(_entity, written, target)
        && (Database.References.Named(_entity, written) ?? target) == target;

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
