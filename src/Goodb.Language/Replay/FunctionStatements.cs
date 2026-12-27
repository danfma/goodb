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
        var problem = Readers(migration.Database, module, declared.Name)
            .Select(x =>
                (x.Owner, DefaultCall.Of(x.Member, Declaring(x.Entity.Module, declared)).Problem)
            )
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

        if (
            Readers(migration.Database, module, statement.Name).FirstOrDefault() is
            { Owner: { } reader }
        )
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

    /// <summary>
    /// The members of every module, and the columns that stay of members that left, whose default calls the function of
    /// <paramref name="module"/> (072).
    /// </summary>
    public static IEnumerable<(string Owner, ReplayedEntity Entity, PropertyModel Member)> Readers(
        ReplayedDatabase database,
        ReplayedModule module,
        string function
    )
    {
        foreach (
            var entity in database.Modules.SelectMany(x => x.Entities.Values).OrderBy(x => x.Id)
        )
        {
            var members = database
                .FilledMembersOf(entity)
                .Where(x =>
                    x.Default?.Function == function
                    && (x.Default.Call!.Library ?? entity.Module.Name) == module.Name
                );

            // An entity of another module is named with it.
            var owner = entity.Module == module ? entity.Name : entity.QualifiedName.ToString();

            foreach (var member in members)
            {
                yield return (owner, entity, member);
            }
        }
    }

    // What the defaults of a module would call if the function were declared so.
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
