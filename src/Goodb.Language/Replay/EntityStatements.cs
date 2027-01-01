using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>The statements about whole entities. Each gives whether it was applied.</summary>
internal static class EntityStatements
{
    public static bool Create(ReplayedMigration migration, CreateEntity statement)
    {
        if (statement.IsView && !ViewStatements.GivesWay(migration, statement))
        {
            return false;
        }

        if (statement.Origin != EntityOrigin.Created && Existing(migration, statement) is { } known)
        {
            return DeclareAnew(migration, known, statement);
        }

        if (statement.Origin == EntityOrigin.Adopted)
        {
            migration.Refuse(
                statement.Entity.Location,
                $"'adopt' is for an external entity, and there is no entity '{statement.Entity.Name}'; "
                    + "'create entity' makes one."
            );

            return false;
        }

        var name = statement.Entity.Name;
        var module = migration.LiveModule(statement.Entity.Module!, statement.Entity.Location);

        if (module is null || !IsFree(migration, module, statement.Entity))
        {
            return false;
        }

        var database = migration.Database;
        var model = WithoutRepeatedTargets(migration, Declared(migration, statement));
        var targets = ReferenceTargets.Of([model, .. module.Live.Values]);

        if (
            migration.RefuseForEach(
                SessionRules.ProblemsOf(
                    module.Name,
                    model,
                    targets,
                    database.Convention,
                    database.SessionsSeenBy(module),
                    database.Target
                ),
                statement.Entity.Location
            )
        )
        {
            return false;
        }

        if (database.KeptHolding(database.TableOf(module, model)) is { } kept)
        {
            migration.Refuse(statement.Entity.Location, SharesTableOf(name, kept));

            return false;
        }

        var entity = database.Add(module, model, database.Touch(statement.Location));
        entity.Named = migration.Trace(statement.Location, "added");

        foreach (var member in statement.Members.Where(x => model.Has(x.Name)))
        {
            entity.Traces[member.Name] = entity.Named;
            ExistingRowFills.Apply(migration, entity, member);
        }

        return !KeptColumnRules.Refuse(migration, entity, statement.Entity.Location);
    }

    private static ReplayedEntity? Existing(ReplayedMigration migration, CreateEntity statement) =>
        migration.Database.Module(statement.Entity.Module!) is { } module
        && module.Entities.TryGetValue(statement.Entity.Name, out var entity)
            ? entity
            : null;

    // 'external entity' or 'adopt entity' over one that there is: the table stays, and the declaration is the new one.
    private static bool DeclareAnew(
        ReplayedMigration migration,
        ReplayedEntity entity,
        CreateEntity statement
    )
    {
        // 'external' takes a kept one back by itself: 'restore' would make its foreign keys again, in a table that is
        // no longer of this project.
        if (entity.IsKept && statement.Origin != EntityOrigin.External)
        {
            migration.Refuse(
                statement.Entity.Location,
                $"Entity '{entity.Name}' is kept since {entity.KeptSince}; restore it first."
            );

            return false;
        }

        if (statement.Origin == EntityOrigin.Adopted && entity.Model.IsView)
        {
            migration.Refuse(
                statement.Entity.Location,
                $"'{entity.Name}' is an external view, which has no table to adopt; 'adopt view' takes it with its query."
            );

            return false;
        }

        if (statement.Origin == EntityOrigin.Adopted && !entity.Model.IsExternal)
        {
            migration.Refuse(
                statement.Entity.Location,
                $"Entity '{entity.Name}' is managed already; 'adopt' is for an external one."
            );

            return false;
        }

        var database = migration.Database;

        if (entity.IsKept)
        {
            if (migration.LiveModule(entity.Module.Name, statement.Entity.Location) is null)
            {
                return false;
            }

            database.Restore(entity, database.Touch(statement.Location));
        }

        var model = WithoutRepeatedTargets(migration, Declared(migration, statement));

        // Every member is written anew: none waits any more for the key of an entity that comes later.
        foreach (var reference in entity.Model.References)
        {
            migration.Forget(entity, reference.Name);
        }

        database.Replace(entity, model, database.Touch(statement.Location));

        // The table is or was of another project, so that the declaration says all that this one has of it.
        foreach (var member in entity.KeptMembers.Keys.ToList())
        {
            database.RemoveColumn(entity, member, database.Touch(statement.Location));
        }

        foreach (var member in statement.Members.Where(x => model.Has(x.Name)))
        {
            entity.Traces[member.Name] = migration.Trace(statement.Location, "declared");
        }

        return !KeptColumnRules.Refuse(migration, entity, statement.Entity.Location);
    }

    public static bool Rename(ReplayedMigration migration, RenameEntity statement)
    {
        if (migration.LiveEntity(statement.From) is not { } entity)
        {
            return false;
        }

        var module = migration.LiveModule(statement.To.Module!, statement.To.Location);

        if (module is null || !IsFree(migration, module, statement.To))
        {
            return false;
        }

        var database = migration.Database;
        var old = entity.QualifiedName;
        database.Move(entity, module, statement.To.Name, database.Touch(statement.Location));
        database.Gone[old] = migration.Trace(statement.Location, "renamed");
        entity.Named = migration.Trace(statement.Location, "named");

        return !RefuseKeptTable(migration, entity, statement.Location);
    }

    public static bool Keep(ReplayedMigration migration, KeepDeclaration statement)
    {
        if (migration.LiveEntity(statement.Name) is not { } entity)
        {
            return false;
        }

        // Kept, it could be neither adopted nor dropped as the tables of a project are.
        if (entity.Model.IsExternal)
        {
            migration.Refuse(
                statement.Name.Location,
                $"Entity '{entity.Name}' is external, and there is nothing of it to keep; "
                    + "'drop entity' forgets it."
            );

            return false;
        }

        if (
            EntityColumns
                .ToOne(entity.Model)
                .Any(x =>
                    KeptColumns.RefuseUnheldShare(
                        migration,
                        entity,
                        x,
                        statement.Name.Location,
                        $"drop {x.Name}"
                    )
                )
        )
        {
            return false;
        }

        var columns = new List<KeptColumn>();

        // One that shares every part has no column of its own: its foreign key goes, and 'restore' brings it back.
        foreach (var reference in EntityColumns.ToOne(entity.Model).Where(x => !x.IsAllShared))
        {
            if (
                KeptColumns.OfReference(migration, entity, reference, statement.Name.Location)
                is not { } column
            )
            {
                return false;
            }

            columns.Add(column);
        }

        var database = migration.Database;

        if (
            RefuseSharedColumn(migration, entity, statement.Name.Location)
            || migration.RefuseForEach(
                DeclarationRules.ProblemsOfKept(database, entity),
                entity.Touched.Location!
            )
        )
        {
            return false;
        }

        database.Keep(
            entity,
            columns,
            SharedReferencesOf(migration, entity),
            migration.Label,
            database.Touch(statement.Location)
        );

        return !RefuseKeptTable(migration, entity, statement.Name.Location);
    }

    // The references that share every part, which leave no column behind.
    private static Dictionary<string, SharedReferenceKept> SharedReferencesOf(
        ReplayedMigration migration,
        ReplayedEntity entity
    )
    {
        var convention = migration.Database.Convention;
        var targets = migration.Database.References.TargetsOf(entity, entity.Model);
        var shared = new Dictionary<string, SharedReferenceKept>();

        foreach (var reference in EntityColumns.ToOne(entity.Model).Where(x => x.IsAllShared))
        {
            var target = migration.Reached(entity, reference, out _);

            // A column that is not shared is one of a member that is gone, which the reference never had.
            shared[reference.Name] = new SharedReferenceKept(
                new KeptTarget(
                    target is { IsDropped: false } ? target.QualifiedName.ToString() : null,
                    target?.Name ?? QualifiedTypeName.Parse(reference.TargetEntity).Name
                ),
                [.. targets.ColumnsOf(entity.Model, reference, convention).Where(x => x.IsShared)]
            );
        }

        return shared;
    }

    public static bool Restore(ReplayedMigration migration, RestoreDeclaration statement)
    {
        if (migration.Entity(statement.Name) is not { } entity)
        {
            return false;
        }

        if (entity.Kept is not { } kept)
        {
            migration.Refuse(
                statement.Name.Location,
                $"Entity '{entity.Name}' is not kept; there is nothing to restore."
            );

            return false;
        }

        if (
            migration.LiveModule(entity.Module.Name, statement.Name.Location) is null
            || RefuseDroppedTarget(migration, entity, kept.References, statement)
            || RefuseOtherParts(migration, entity, statement)
        )
        {
            return false;
        }

        var database = migration.Database;
        var references = kept.References.ToList();
        database.Restore(entity, database.Touch(statement.Location));

        return !RefuseKeptTable(migration, entity, statement.Name.Location)
            && !RefuseAddedParts(migration, entity, references, statement.Name.Location);
    }

    // Outside 'declare', a reference does not come back to a key that a 'declare' gave more parts than it kept. One that has
    // others in their place is refused before.
    private static bool RefuseAddedParts(
        ReplayedMigration migration,
        ReplayedEntity entity,
        IReadOnlyList<KeptColumn> references,
        LocationInfo location
    )
    {
        if (migration.IsDeclared)
        {
            return false;
        }

        var targets = migration.Database.References.TargetsOf(entity, entity.Model);

        foreach (var kept in references)
        {
            var reference = entity.Model.References.First(x => x.Name == kept.Member);

            var parts = KeptColumns.PartsOf(
                entity.Model,
                reference,
                targets,
                migration.Database.Convention
            );

            var held = new HashSet<string>(kept.Parts.Select(x => x.Referenced));

            if (held.SetEquals(parts.Select(x => x.Referenced)))
            {
                continue;
            }

            migration.RefuseOtherColumns(entity, kept.Member, location);

            return true;
        }

        return false;
    }

    public static bool Drop(ReplayedMigration migration, DropDeclaration statement)
    {
        if (
            migration.Entity(statement.Name) is not { } entity
            || RefuseReferred(migration, entity, statement.Name.Location)
        )
        {
            return false;
        }

        Forget(migration, entity, statement.Location);

        return true;
    }

    /// <summary>Takes an entity out of the schema, with nothing said of what refers to it.</summary>
    public static void Forget(
        ReplayedMigration migration,
        ReplayedEntity entity,
        LocationInfo location
    )
    {
        var database = migration.Database;
        database.Gone[entity.QualifiedName] = migration.Trace(location, "dropped");
        database.Drop(entity);
    }

    /// <summary>Refuses to take away an entity that a live member of another one refers to.</summary>
    public static bool RefuseReferred(
        ReplayedMigration migration,
        ReplayedEntity entity,
        LocationInfo location
    )
    {
        if (Referring(migration, entity) is not { } referring)
        {
            return false;
        }

        migration.Refuse(
            location,
            $"{referring} still refers to {entity.Name}; keep or drop it first."
        );

        return true;
    }

    /// <summary>
    /// Whether a change has put the table of an entity where another one is, of which one is kept, which it says.
    /// </summary>
    public static bool RefuseKeptTable(
        ReplayedMigration migration,
        ReplayedEntity entity,
        LocationInfo location
    )
    {
        if (migration.Database.SharingAKeptTable(entity) is not { } other)
        {
            return false;
        }

        var (moved, kept) = other.IsKept ? (entity, other) : (other, entity);
        migration.Refuse(location, SharesTableOf(moved.Name, kept));

        return true;
    }

    private static string SharesTableOf(string entity, ReplayedEntity kept) =>
        $"'{entity}' would have the table of the kept entity '{kept.Name}'.";

    // Two members on one column are let be between two changes of a live entity, but not into its keeping.
    private static bool RefuseSharedColumn(
        ReplayedMigration migration,
        ReplayedEntity entity,
        LocationInfo location
    )
    {
        var convention = migration.Database.Convention;
        var targets = migration.Database.References.TargetsOf(entity, entity.Model);
        var members = entity.Model.OwnColumnsByMember(targets, convention).ToList();

        var columns = migration
            .Database.ColumnsOf(entity)
            .SelectMany(x => x.Parts.Select(part => (x.Member, part.Column)))
            .Concat(members);

        var seen = new List<(string Member, string Column)>();

        foreach (var (member, column) in columns)
        {
            var holder = seen.FirstOrDefault(x =>
                MemberDeclarations.IsSameColumn(x.Column, column, migration.Database.Target)
            );

            if (holder.Member is not null)
            {
                migration.Refuse(
                    location,
                    $"The column '{column}' of {entity.Name}.{member} is that of '{holder.Member}' at this point."
                );

                return true;
            }

            seen.Add((member, column));
        }

        return false;
    }

    private static bool IsFree(
        ReplayedMigration migration,
        ReplayedModule module,
        DeclarationName name
    )
    {
        if (!module.Entities.TryGetValue(name.Name, out var entity))
        {
            return !ViewStatements.RefuseNameOfView(migration, module, name);
        }

        migration.Refuse(
            name.Location,
            entity.KeptSince is { } since
                ? $"Entity '{entity.Name}' is kept since {since}; write 'restore entity {entity.Name}', or "
                    + "'drop entity' it first."
                : $"Entity '{entity.Name}' already exists; {entity.Named}."
        );

        return false;
    }

    // Reported where the table is created: its SQL runs even when a later statement of the file drops it.
    private static EntityModel WithoutRepeatedTargets(
        ReplayedMigration migration,
        EntityModel model
    )
    {
        var repeated = model
            .Constraints.Where(x => TableShapeRules.RepeatedTargets(x).Any())
            .ToList();

        foreach (var problem in repeated.SelectMany(TableShapeRules.RepeatedTargets))
        {
            migration.Report(problem);
        }

        return model.WithoutConstraints((constraint, _) => repeated.Contains(constraint));
    }

    private static EntityModel Declared(ReplayedMigration migration, CreateEntity statement)
    {
        var model = new EntityModel(
            statement.Entity.Name,
            new EquatableArray<PropertyModel>([]),
            new EquatableArray<ReferenceModel>([]),
            statement.Table,
            Kind: EntityKind.Concrete,
            Extends: new EquatableArray<string>([]),
            Constraints: new EquatableArray<ConstraintModel>([
                .. statement.Constraints,
                .. statement.Members.SelectMany(x => x.Parsed.Constraints),
            ]),
            SchemaOverride: statement.Schema,
            NameLocation: statement.Entity.Location
        )
        {
            Indexes = new EquatableArray<IndexModel>([
                .. statement.Indexes,
                .. statement.Members.SelectMany(x => x.Parsed.Indexes),
            ]),
            Policies = statement.Policies,
            IsExternal = statement.Origin == EntityOrigin.External,
            View = statement.IsView ? new ViewModel(Query: null) : null,
        };

        // Each name once, so that the members of many entities are read in a time that grows with them.
        var names = new HashSet<string>(System.StringComparer.Ordinal);
        var properties = new List<PropertyModel>();
        var references = new List<ReferenceModel>();
        var collections = new List<TableCollectionModel>();

        foreach (var member in statement.Members)
        {
            if (!names.Add(member.Name))
            {
                migration.Refuse(
                    LocationOf(member.Parsed),
                    $"{statement.Entity.Name} has '{member.Name}' twice."
                );
            }
            else if (member.Parsed is ValueMember value)
            {
                properties.Add(value.Property);
            }
            else if (member.Parsed is ReferenceMember reference)
            {
                references.Add(reference.Reference);
            }
            else if (member.Parsed is TableCollectionMember collection)
            {
                collections.Add(collection.Collection);
            }
        }

        return model with
        {
            Properties = new EquatableArray<PropertyModel>([.. properties]),
            References = new EquatableArray<ReferenceModel>([.. references]),
            Collections = new EquatableArray<TableCollectionModel>([.. collections]),
        };
    }

    private static LocationInfo LocationOf(ParsedMember member) =>
        member switch
        {
            ValueMember value => value.Property.NameLocation!,
            ReferenceMember reference => reference.Reference.NameLocation!,
            TableCollectionMember collection => collection.Collection.NameLocation,
            _ => throw new System.NotSupportedException(member.GetType().Name),
        };

    // A live member of another entity that refers to this one, as 'Order.coupon'.
    private static string? Referring(ReplayedMigration migration, ReplayedEntity entity) =>
        migration
            .Database.References.Of(entity)
            .Where(x => x.Owner != entity && !x.Owner.IsKept)
            .Select(x => $"{x.Owner.Name}.{x.Member}")
            .FirstOrDefault();

    private static bool RefuseOtherParts(
        ReplayedMigration migration,
        ReplayedEntity entity,
        RestoreDeclaration statement
    )
    {
        migration.Database.NameKeyParts();

        // A part of its own key does not go without a 'declare'.
        var key = EntityColumns.KeyMemberNames(entity.Model);

        return entity.Kept!.References.Any(x =>
            KeptColumns.RefuseOtherParts(
                migration,
                x,
                statement.Name.Location,
                key.Contains(x.Member)
                    ? "write it with 'declare'"
                    : $"write 'alter entity {entity.Name} {{ drop {x.Member} }}' above this line"
            )
        );
    }

    // A kept reference whose target was dropped cannot come back.
    private static bool RefuseDroppedTarget(
        ReplayedMigration migration,
        ReplayedEntity entity,
        IReadOnlyList<KeptColumn> references,
        RestoreDeclaration statement
    )
    {
        var gone =
            references.FirstOrDefault(x => x.Target!.Entity is null)?.Member
            ?? entity.Kept!.Shared.FirstOrDefault(x => x.Value.Target.Entity is null).Key;

        if (gone is null)
        {
            return false;
        }

        migration.Refuse(
            statement.Name.Location,
            $"{entity.Name}.{gone} referred to an entity that was dropped; write "
                + $"'alter entity {entity.Name} {{ drop {gone} }}' above this line."
        );

        return true;
    }
}
