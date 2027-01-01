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
        )
        {
            return false;
        }

        if (statement.IsAdopted)
        {
            return Adopt(migration, module, statement);
        }

        if (!statement.IsNew && !Exists(migration, module, statement.View))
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

        if (module.Entities.TryGetValue(name, out var entity))
        {
            migration.Refuse(
                location,
                entity.Model.IsExternal
                    ? $"'{name}' is an external {entity.Model.Noun} of module '{module.Name}'; 'adopt view' takes it as it is."
                    : $"There is an entity '{name}' in module '{module.Name}' already."
            );

            return false;
        }

        module.PutView(ModelAt(migration, module, statement));

        return true;
    }

    public static bool Drop(ReplayedMigration migration, DropView statement)
    {
        if (
            RefuseInDeclare(migration, statement)
            || migration.LiveModule(statement.View.Module!, statement.View.Location)
                is not { } module
        )
        {
            return false;
        }

        // Of one that the migrations did not make, nothing is dropped.
        if (External(module, statement.View.Name) is { } external)
        {
            EntityStatements.Forget(migration, external, statement.Location);

            return true;
        }

        if (!Exists(migration, module, statement.View))
        {
            return false;
        }

        module.ForgetView(statement.View.Name);

        return true;
    }

    /// <summary>
    /// Makes way for an <c>external view</c>: a view of the migrations of that name is one that something else makes from
    /// here on, and stays as it is. A table is no view, so an entity of the project is dropped by a statement of its own.
    /// </summary>
    public static bool GivesWay(ReplayedMigration migration, CreateEntity statement)
    {
        var view = statement.Entity;

        if (
            RefuseInDeclare(migration, statement)
            || migration.LiveModule(view.Module!, view.Location) is not { } module
        )
        {
            return false;
        }

        if (!module.Entities.TryGetValue(view.Name, out var entity))
        {
            module.ForgetView(view.Name);

            return true;
        }

        if (!entity.Model.IsExternal)
        {
            migration.Refuse(
                view.Location,
                $"Entity '{entity.Name}' has a table of this project, and a view is another thing; write 'drop entity {entity.Name}' first."
            );

            return false;
        }

        return !EntityStatements.RefuseReferred(migration, entity, view.Location);
    }

    // The view stays as it is, and its query is of the project from here on. One may be declared as an external entity,
    // as all were before there were views.
    private static bool Adopt(
        ReplayedMigration migration,
        ReplayedModule module,
        DeclareView statement
    )
    {
        var name = statement.View.Name;

        if (!module.Entities.TryGetValue(name, out var external) || !external.Model.IsExternal)
        {
            migration.Refuse(
                statement.View.Location,
                module.HasView(name)
                    ? $"View '{name}' is of the migrations already; 'adopt' is for an external one."
                    : $"'adopt' is for what is external, and there is no external view '{name}', nor an external entity; 'create view' makes one."
            );

            return false;
        }

        if (EntityStatements.RefuseReferred(migration, external, statement.View.Location))
        {
            return false;
        }

        EntityStatements.Forget(migration, external, statement.Location);
        module.PutView(ModelAt(migration, module, statement));

        return true;
    }

    private static ReplayedEntity? External(ReplayedModule module, string name) =>
        module.Entities.TryGetValue(name, out var entity) && entity.Model.IsExternalView
            ? entity
            : null;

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
            External(module, view.Name) is null
                ? $"There is no view '{view.Name}' in module '{module.Name}'."
                : $"'{view.Name}' is an external view, which the migrations do not change; write 'external view {view.Name}' whole."
        );

        return false;
    }

    // 'select distinct (…)' is the call where the module has a 'function distinct' at this statement, as in the build. Files
    // of before (#311) have it as distinct values there, and one that was applied is never written again: where the call says
    // nothing and distinct values do, it stays what it was.
    private static EntityModel ModelAt(
        ReplayedMigration migration,
        ReplayedModule module,
        DeclareView statement
    )
    {
        var asValues = Model(module, statement, statement.Query);

        if (
            module.Function(UnitParser.DistinctFunction) is null
            || statement.QueryCallingDistinct is not { } calling
        )
        {
            return asValues;
        }

        var asCall = Model(module, statement, calling);
        var state = migration.Database.Snapshot();
        var convention = migration.Database.Convention;

        return
            ReplayedViewRules.IsRead(asCall, state, convention)
            || !ReplayedViewRules.IsRead(asValues, state, convention)
            ? asCall
            : asValues;
    }

    private static EntityModel Model(
        ReplayedModule module,
        DeclareView statement,
        QueryModel query
    ) =>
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
            View = new ViewModel(query) { IsMaterialized = statement.IsMaterialized },
            Indexes = statement.Indexes,
        };
}
