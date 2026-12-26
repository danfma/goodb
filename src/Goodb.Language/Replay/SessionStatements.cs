using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.SourceGeneration.Replay;

/// <summary>The statements about session values (041). Each gives whether it was applied.</summary>
internal static class SessionStatements
{
    public static bool Create(ReplayedMigration migration, CreateSession statement)
    {
        var declared = statement.Session;

        if (ModuleOf(migration, statement.Location) is not { } module)
        {
            return false;
        }

        if (module.Session(declared.Name) is not null)
        {
            migration.Refuse(
                declared.Location,
                $"Module '{module.Name}' already has a session value '{declared.Name}'."
            );

            return false;
        }

        module.Put(new ReplayedSession(declared));

        if (
            !migration.RefuseForEach(
                SessionRules.ProblemsOfValues(migration.Database),
                declared.Location
            )
        )
        {
            return true;
        }

        module.Forget(declared.Name);

        return false;
    }

    public static bool Alter(ReplayedMigration migration, AlterSession statement)
    {
        var declared = statement.Session;

        if (
            ModuleOf(migration, statement.Location) is not { } module
            || Existing(migration, module, declared.Name, declared.Location) is not { } before
        )
        {
            return false;
        }

        var readers = module.Entities.Values.Where(x => x.Model.Reads(declared.Name)).ToList();
        var isRetyped = before.Declaration.Type != declared.Type;

        if (isRetyped && readers.FirstOrDefault() is { } reader)
        {
            migration.Refuse(
                declared.Location,
                $"'{reader.Name}' reads 'session::{declared.Name}', so its type cannot change; remove what reads it "
                    + "first, and add it again."
            );

            return false;
        }

        module.Put(new ReplayedSession(declared));

        if (
            !migration.RefuseForEach(
                SessionRules.ProblemsOfValues(migration.Database),
                declared.Location
            )
        )
        {
            return true;
        }

        module.Put(before);

        return false;
    }

    public static bool Drop(ReplayedMigration migration, DropSession statement)
    {
        if (
            ModuleOf(migration, statement.Location) is not { } module
            || Existing(migration, module, statement.Name, statement.Location) is null
        )
        {
            return false;
        }

        if (
            module
                .Entities.Values.OrderBy(x => x.Id)
                .FirstOrDefault(x => x.Model.Reads(statement.Name)) is
            { } reader
        )
        {
            migration.Refuse(
                statement.Location,
                $"'{reader.Name}' still reads 'session::{statement.Name}' in a policy or a default."
            );

            return false;
        }

        module.Forget(statement.Name);

        return true;
    }

    // A session value is of the module of the scope, as an entity without a module in front of it.
    private static ReplayedModule? ModuleOf(ReplayedMigration migration, LocationInfo location) =>
        migration.ModuleNameOf(new DeclarationName(null, "session", location)) is { } name
            ? migration.LiveModule(name, location)
            : null;

    private static ReplayedSession? Existing(
        ReplayedMigration migration,
        ReplayedModule module,
        string name,
        LocationInfo location
    )
    {
        if (module.Session(name) is { } session)
        {
            return session;
        }

        migration.Refuse(location, $"Module '{module.Name}' has no session value '{name}'.");

        return null;
    }
}
