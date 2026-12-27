using System.Linq;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.SourceGeneration.Replay;

/// <summary>The statements about modules. Each gives whether it was applied.</summary>
internal static class ModuleStatements
{
    public static bool Create(ReplayedMigration migration, CreateModule statement)
    {
        var name = statement.Module.Name;
        migration.Scope = name;

        if (!IsFree(migration, statement.Module))
        {
            return false;
        }

        migration.Database.CreateModule(name, statement.Schema, migration.Path);

        return true;
    }

    public static bool Alter(ReplayedMigration migration, AlterModule statement)
    {
        var location = statement.Module.Location;

        if (migration.LiveModule(statement.Module.Name, location) is not { } module)
        {
            return false;
        }

        if (statement.RemovesSchema && module.Schema is null)
        {
            migration.Refuse(location, $"Module '{module.Name}' has no '@schema' to remove.");

            return false;
        }

        if (statement.RemovesSchema || statement.Schema is not null)
        {
            var database = migration.Database;
            database.SetModuleSchema(module, statement.Schema, database.Touch(statement.Location));

            return !RefuseKeptTableOf(migration, module, statement);
        }

        return true;
    }

    public static bool Rename(ReplayedMigration migration, RenameModule statement)
    {
        if (
            migration.LiveModule(statement.From.Name, statement.From.Location) is not { } module
            || !IsFree(migration, statement.To)
        )
        {
            return false;
        }

        var database = migration.Database;

        if (migration.Scope == module.Name)
        {
            migration.Scope = statement.To.Name;
        }

        database.RenameModule(module, statement.To.Name, database.Touch(statement.Location));

        // A setting without '@setting' follows the name of its module, and may then be that of another value.
        if (migration.RefuseForEach(SessionRules.ProblemsOfValues(database), statement.To.Location))
        {
            return false;
        }

        return !RefuseKeptTableOf(migration, module, statement);
    }

    public static bool Keep(ReplayedMigration migration, KeepDeclaration statement)
    {
        if (migration.LiveModule(statement.Name.Name, statement.Name.Location) is not { } module)
        {
            return false;
        }

        if (
            module.Entities.Values.Where(x => !x.IsKept).OrderBy(x => x.Id).FirstOrDefault() is
            { } live
        )
        {
            migration.Refuse(
                statement.Name.Location,
                $"Module '{module.Name}' still has '{live.Name}'; keep or drop its entities first."
            );

            return false;
        }

        migration.Database.KeepModule(module, migration.Label);

        return true;
    }

    public static bool Restore(ReplayedMigration migration, RestoreDeclaration statement)
    {
        var name = statement.Name.Name;

        if (migration.Database.Module(name) is not { KeptSince: not null } module)
        {
            migration.Refuse(
                statement.Name.Location,
                $"There is no kept module '{name}' to restore."
            );

            return false;
        }

        migration.Database.RestoreModule(module);

        return true;
    }

    public static bool Drop(ReplayedMigration migration, DropDeclaration statement)
    {
        var name = statement.Name.Name;

        if (migration.Database.Module(name) is not { } module)
        {
            migration.Refuse(statement.Name.Location, $"There is no module '{name}' to drop.");

            return false;
        }

        if (module.Entities.Values.OrderBy(x => x.Id).FirstOrDefault() is { } entity)
        {
            migration.Refuse(
                statement.Name.Location,
                $"Module '{name}' still has '{entity.Name}'; drop its entities first."
            );

            return false;
        }

        var called = module
            .Functions.SelectMany(x =>
                FunctionStatements
                    .Readers(migration.Database, module, x.Name)
                    .Select(r => (r.Owner, Function: x.Name))
            )
            .FirstOrDefault();

        if (called.Owner is not null)
        {
            migration.Refuse(
                statement.Name.Location,
                $"'{called.Owner}' still calls '{name}.{called.Function}' in a default."
            );

            return false;
        }

        migration.Database.DropModule(module);

        return true;
    }

    private static bool IsFree(ReplayedMigration migration, DeclarationName name)
    {
        if (migration.Database.Module(name.Name) is not { } module)
        {
            return true;
        }

        migration.Refuse(
            name.Location,
            module.KeptSince is { } since
                ? $"Module '{name.Name}' is kept since {since}; restore it, or drop it first."
                : $"Module '{name.Name}' already exists."
        );

        return false;
    }

    // Moving the tables of a module may put one where a kept table is.
    private static bool RefuseKeptTableOf(
        ReplayedMigration migration,
        ReplayedModule module,
        ChangeStatement statement
    )
    {
        if (!migration.Database.HasKept)
        {
            return false;
        }

        return module
            .Entities.Values.OrderBy(x => x.Id)
            .ToList()
            .Any(x => EntityStatements.RefuseKeptTable(migration, x, statement.Location));
    }
}
