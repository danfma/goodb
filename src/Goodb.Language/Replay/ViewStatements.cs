using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// The statements about views (099). Each gives whether it was applied. What a view reads is judged at the end of its
/// migration: see <see cref="ReplayedViewRules"/>.
/// </summary>
internal static class ViewStatements
{
    public static bool Declare(ReplayedMigration migration, DeclareView statement)
    {
        var name = statement.View.Name;
        var location = statement.View.Location;

        if (
            RefuseInDeclare(migration, statement)
            || migration.LiveModule(statement.View.Module!, location) is not { } module
            || (!statement.IsNew && !Exists(migration, module, statement.View))
        )
        {
            return false;
        }

        if (statement.IsNew && module.HasView(name))
        {
            migration.Refuse(
                location,
                $"There is a view '{name}' in module '{module.Name}' already; 'alter view' changes it."
            );

            return false;
        }

        if (module.Entities.ContainsKey(name))
        {
            migration.Refuse(
                location,
                $"There is an entity '{name}' in module '{module.Name}' already."
            );

            return false;
        }

        module.PutView(Model(module, statement));

        return true;
    }

    public static bool Drop(ReplayedMigration migration, DropView statement)
    {
        if (
            RefuseInDeclare(migration, statement)
            || migration.LiveModule(statement.View.Module!, statement.View.Location)
                is not { } module
            || !Exists(migration, module, statement.View)
        )
        {
            return false;
        }

        module.ForgetView(statement.View.Name);

        return true;
    }

    /// <summary>Refuses to give an entity the name of a view of the module, which C# would have twice.</summary>
    public static bool RefuseNameOfView(
        ReplayedMigration migration,
        ReplayedModule module,
        DeclarationName entity
    )
    {
        if (!module.HasView(entity.Name))
        {
            return false;
        }

        migration.Refuse(
            entity.Location,
            $"There is a view '{entity.Name}' in module '{module.Name}' already; drop it first."
        );

        return true;
    }

    // A 'declare' says what the SQL of a person does, and the views are made again around it.
    private static bool RefuseInDeclare(ReplayedMigration migration, StructuralStatement statement)
    {
        if (!migration.IsDeclared)
        {
            return false;
        }

        migration.Refuse(
            statement.Location,
            "a statement about a view is not part of 'declare'; write it on its own."
        );

        return true;
    }

    private static bool Exists(
        ReplayedMigration migration,
        ReplayedModule module,
        DeclarationName view
    )
    {
        if (module.HasView(view.Name))
        {
            return true;
        }

        migration.Refuse(
            view.Location,
            $"There is no view '{view.Name}' in module '{module.Name}'."
        );

        return false;
    }

    private static EntityModel Model(ReplayedModule module, DeclareView statement) =>
        new(
            statement.View.Name,
            new EquatableArray<PropertyModel>([]),
            new EquatableArray<ReferenceModel>([]),
            statement.Table,
            Extends: new EquatableArray<string>([]),
            Constraints: new EquatableArray<ConstraintModel>([]),
            SchemaOverride: statement.Schema,
            NameLocation: statement.View.Location
        )
        {
            Module = module.Name,
            View = new ViewModel(statement.Query),
        };
}
