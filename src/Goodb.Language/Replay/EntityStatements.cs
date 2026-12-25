using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>The statements about whole entities. Each gives whether it was applied.</summary>
internal static class EntityStatements
{
    public static bool Create(ReplayedMigration migration, CreateEntity statement)
    {
        var name = statement.Entity.Name;
        var module = migration.LiveModule(statement.Entity.Module!, statement.Entity.Location);

        if (module is null || !IsFree(migration, module, statement.Entity))
        {
            return false;
        }

        var database = migration.Database;
        var model = Declared(migration, statement);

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
            EntityAlteration.Fill(migration, entity, member);
        }

        return true;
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
        var oldName = entity.Name;

        if (module != entity.Module)
        {
            Bind(migration, entity);
        }

        database.Move(entity, module, statement.To.Name, database.Touch(statement.Location));
        FollowMovedReferrers(migration, entity, oldName);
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

        var columns = new List<KeptColumn>();

        foreach (var reference in EntityColumns.ToOne(entity.Model))
        {
            if (
                EntityAlteration.Kept(migration, entity, reference, statement.Name.Location)
                is not { } column
            )
            {
                return false;
            }

            columns.Add(column);
        }

        var database = migration.Database;
        database.Keep(entity, columns, migration.Label, database.Touch(statement.Location));
        Unbind(migration, entity);

        return true;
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
            || RefuseKeptTable(migration, entity, statement.Name.Location)
            || RefuseDroppedTarget(migration, entity, kept.References, statement)
        )
        {
            return false;
        }

        foreach (var column in kept.References)
        {
            if (Find(migration.Database, column.Target!.Entity!) is { } target)
            {
                migration.Bindings[(entity, column.Member)] = target;
            }
        }

        var database = migration.Database;
        database.Restore(entity, database.Touch(statement.Location));

        return true;
    }

    public static bool Drop(ReplayedMigration migration, DropDeclaration statement)
    {
        if (migration.Entity(statement.Name) is not { } entity)
        {
            return false;
        }

        if (Referring(migration, entity) is { } referring)
        {
            migration.Refuse(
                statement.Name.Location,
                $"{referring} still refers to {entity.Name}; keep or drop it first."
            );

            return false;
        }

        var database = migration.Database;
        database.Gone[entity.QualifiedName] = migration.Trace(statement.Location, "dropped");
        database.Drop(entity);
        Unbind(migration, entity);

        return true;
    }

    /// <summary>Whether a change has put the table of a live entity where a kept one is, which it says.</summary>
    public static bool RefuseKeptTable(
        ReplayedMigration migration,
        ReplayedEntity entity,
        Diagnostics.LocationInfo location
    )
    {
        var database = migration.Database;

        if (database.KeptHolding(database.TableOf(entity), entity) is not { } kept)
        {
            return false;
        }

        migration.Refuse(location, SharesTableOf(entity.Name, kept));

        return true;
    }

    private static string SharesTableOf(string entity, ReplayedEntity kept) =>
        $"'{entity}' would have the table of the kept entity '{kept.Name}'.";

    private static bool IsFree(
        ReplayedMigration migration,
        ReplayedModule module,
        DeclarationName name
    )
    {
        if (!module.Entities.TryGetValue(name.Name, out var entity))
        {
            return true;
        }

        migration.Refuse(
            name.Location,
            entity.KeptSince is { } since
                ? $"Entity '{entity.Name}' is kept since {since}; write 'restore entity {entity.Name};', or "
                    + "'drop entity' it first."
                : $"Entity '{entity.Name}' already exists; {entity.Named}."
        );

        return false;
    }

    private static EntityModel Declared(ReplayedMigration migration, CreateEntity statement)
    {
        var model = new EntityModel(
            statement.Entity.Name,
            new EquatableArray<PropertyModel>([]),
            new EquatableArray<ReferenceModel>([]),
            statement.Table,
            IsAbstract: false,
            Extends: new EquatableArray<string>([]),
            Constraints: statement.Constraints,
            SchemaOverride: statement.Schema,
            NameLocation: statement.Entity.Location
        );

        // Each name once, so that the members of many entities are read in a time that grows with them.
        var names = new HashSet<string>(System.StringComparer.Ordinal);
        var properties = new List<PropertyModel>();
        var references = new List<ReferenceModel>();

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
        }

        return model with
        {
            Properties = new EquatableArray<PropertyModel>([.. properties]),
            References = new EquatableArray<ReferenceModel>([.. references]),
        };
    }

    private static Diagnostics.LocationInfo LocationOf(ParsedMember member) =>
        member switch
        {
            ValueMember value => value.Property.NameLocation!,
            ReferenceMember reference => reference.Reference.NameLocation!,
            _ => throw new System.NotSupportedException(member.GetType().Name),
        };

    // Before an entity changes module: its references, and those to it, must go on meaning what they do.
    private static void Bind(ReplayedMigration migration, ReplayedEntity entity)
    {
        var module = entity.Module;

        foreach (var reference in entity.Model.References)
        {
            if (module.Entities.TryGetValue(reference.TargetEntity, out var target))
            {
                migration.Bindings[(entity, reference.Name)] = target;
            }
        }

        foreach (var referrer in migration.Database.Referrers(module, entity.Name))
        {
            foreach (var reference in referrer.Model.References)
            {
                if (!referrer.IsKept && reference.TargetEntity == entity.Name)
                {
                    migration.Bindings[(referrer, reference.Name)] = entity;
                }
            }
        }
    }

    // Those that an earlier move took to another module still mean it, under its new name.
    private static void FollowMovedReferrers(
        ReplayedMigration migration,
        ReplayedEntity entity,
        string oldName
    )
    {
        var bound = migration
            .Bindings.Where(x => x.Value == entity)
            .Select(x => x.Key)
            .OrderBy(x => x.Owner.Id)
            .ToList();

        foreach (var (owner, member) in bound)
        {
            var references = owner.Model.References;

            if (!references.Any(x => x.Name == member && x.TargetEntity == oldName))
            {
                continue;
            }

            var model = owner.Model with
            {
                References = new EquatableArray<ReferenceModel>([
                    .. references.Select(x =>
                        x.Name == member ? x with { TargetEntity = entity.Name } : x
                    ),
                ]),
            };

            migration.Database.Replace(owner, model, owner.Touched);
        }
    }

    private static void Unbind(ReplayedMigration migration, ReplayedEntity owner)
    {
        foreach (var reference in owner.Model.References)
        {
            migration.Bindings.Remove((owner, reference.Name));
        }
    }

    // A live member of another entity that refers to this one, as 'Order.coupon'.
    private static string? Referring(ReplayedMigration migration, ReplayedEntity entity)
    {
        var moved = migration
            .Bindings.Where(x => x.Value == entity)
            .Select(x => x.Key.Owner)
            .OrderBy(x => x.Id);

        bool Reaches(ReplayedEntity owner, ReferenceModel reference) =>
            migration.Bindings.TryGetValue((owner, reference.Name), out var bound)
                ? bound == entity
                : owner.Module == entity.Module && reference.TargetEntity == entity.Name;

        return migration
            .Database.Referrers(entity.Module, entity.Name)
            .Concat(moved)
            .Where(x => x != entity && !x.IsKept && !x.IsDropped)
            .SelectMany(
                x => x.Model.References,
                (owner, reference) => (Owner: owner, Reference: reference)
            )
            .Where(x => Reaches(x.Owner, x.Reference))
            .Select(x => $"{x.Owner.Name}.{x.Reference.Name}")
            .FirstOrDefault();
    }

    // A kept reference whose target was dropped cannot come back.
    private static bool RefuseDroppedTarget(
        ReplayedMigration migration,
        ReplayedEntity entity,
        IReadOnlyList<KeptColumn> references,
        RestoreDeclaration statement
    )
    {
        if (references.FirstOrDefault(x => x.Target!.Entity is null) is not { } gone)
        {
            return false;
        }

        migration.Refuse(
            statement.Name.Location,
            $"{entity.Name}.{gone.Member} referred to an entity that was dropped; write "
                + $"'alter entity {entity.Name} {{ drop {gone.Member}; }}' above this line."
        );

        return true;
    }

    private static ReplayedEntity? Find(ReplayedDatabase database, string qualifiedName)
    {
        var dot = qualifiedName.IndexOf('.');

        return
            database.Module(qualifiedName.Substring(0, dot)) is { } module
            && module.Entities.TryGetValue(qualifiedName.Substring(dot + 1), out var entity)
            ? entity
            : null;
    }
}
