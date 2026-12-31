using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// The statements about functions of the database that a default (066), an index (101) or a view (099) calls. Each gives whether it was
/// applied. A view is held to what a function became at the end of the migration (<see cref="ReplayedViewRules"/>).
/// </summary>
internal static class FunctionStatements
{
    public static bool Create(ReplayedMigration migration, CreateFunction statement)
    {
        var declared = statement.Function;

        if (ModuleOf(migration, statement.Location) is not { } module)
        {
            return false;
        }

        if (module.Function(declared.Name) is not null)
        {
            migration.Refuse(
                declared.Location,
                $"Module '{module.Name}' already has a function '{declared.Name}'."
            );

            return false;
        }

        module.Put(declared);

        return true;
    }

    public static bool Alter(ReplayedMigration migration, AlterFunction statement)
    {
        var declared = statement.Function;

        if (
            ModuleOf(migration, statement.Location) is not { } module
            || Existing(migration, module, declared.Name, declared.Location) is null
        )
        {
            return false;
        }

        // What calls it is held to the new declaration.
        var problem = migration
            .Database.CallersOf(module, declared.Name)
            .Select(x => (Call: x, Problem: x.ProblemWith(Declaring(x.Entity.Module, declared))))
            .FirstOrDefault(x => x.Problem is not null);

        if (problem.Problem is not null)
        {
            migration.Refuse(
                declared.Location,
                $"'{problem.Call.Owner}' calls '{declared.Name}' in {problem.Call.Place}: {problem.Problem}."
            );

            return false;
        }

        module.Put(declared);

        return true;
    }

    public static bool Drop(ReplayedMigration migration, DropFunction statement)
    {
        if (
            ModuleOf(migration, statement.Location) is not { } module
            || Existing(migration, module, statement.Name, statement.Location) is null
        )
        {
            return false;
        }

        if (migration.Database.CallersOf(module, statement.Name).FirstOrDefault() is { } caller)
        {
            migration.Refuse(
                statement.Location,
                $"'{caller.Owner}' still calls '{statement.Name}' in {caller.Place}."
            );

            return false;
        }

        if (migration.Database.ViewCalling(module, statement.Name) is { } view)
        {
            migration.Refuse(
                statement.Location,
                $"The view '{view}' still calls '{statement.Name}'."
            );

            return false;
        }

        module.ForgetFunction(statement.Name);

        return true;
    }

    // What the calls of a module would find if the function were declared so.
    private static DeclaredFunctions Declaring(ReplayedModule module, DatabaseFunction declared) =>
        new(module.Name, (_, _) => declared);

    // A function is of the module of the scope, as a session value is.
    private static ReplayedModule? ModuleOf(ReplayedMigration migration, LocationInfo location) =>
        migration.ModuleNameOf(new DeclarationName(null, "function", location)) is { } name
            ? migration.LiveModule(name, location)
            : null;

    private static DatabaseFunction? Existing(
        ReplayedMigration migration,
        ReplayedModule module,
        string name,
        LocationInfo location
    )
    {
        if (module.Function(name) is { } function)
        {
            return function;
        }

        migration.Refuse(location, $"Module '{module.Name}' has no function '{name}'.");

        return null;
    }
}
