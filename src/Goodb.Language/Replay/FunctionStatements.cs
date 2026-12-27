using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// The statements about functions of the database that a default calls (066). Each gives whether it was applied.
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
        var problem = Readers(migration, module, declared.Name)
            .Select(x => (x.Owner, DefaultCall.Of(x.Member, module.Name, [declared]).Problem))
            .FirstOrDefault(x => x.Problem is not null);

        if (problem.Problem is not null)
        {
            migration.Refuse(
                declared.Location,
                $"'{problem.Owner}' calls '{declared.Name}' in a default: {problem.Problem}."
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

        if (Readers(migration, module, statement.Name).FirstOrDefault() is { Owner: { } reader })
        {
            migration.Refuse(
                statement.Location,
                $"'{reader}' still calls '{statement.Name}' in a default."
            );

            return false;
        }

        module.ForgetFunction(statement.Name);

        return true;
    }

    // The members, and the columns that stay of members that left, whose default calls the function.
    private static IEnumerable<(string Owner, PropertyModel Member)> Readers(
        ReplayedMigration migration,
        ReplayedModule module,
        string function
    )
    {
        foreach (var entity in module.Entities.Values.OrderBy(x => x.Id))
        {
            var kept = migration.Database.ColumnsOf(entity).Select(x => x.AsMember());
            var members = entity.Model.Properties.Concat(kept);

            foreach (var member in members.Where(x => x.Default?.Call?.Name == function))
            {
                yield return (entity.Name, member);
            }
        }
    }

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
