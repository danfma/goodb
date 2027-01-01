using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Views;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// What is asked of the views at the end of each migration (099): each reads what there is then, and no table and no
/// other view has its name in the database. Between two statements of a file a view may name what is not there any more; only
/// <see cref="IsRead"/> is asked there.
/// </summary>
internal static class ReplayedViewRules
{
    /// <summary>Reports the views of <paramref name="state"/> that do not fit (<c>ORM236</c>).</summary>
    /// <param name="migration">The migration, whose statements were all applied.</param>
    /// <param name="state">The schema that it leaves.</param>
    /// <param name="rules">What knows the names that the tables have.</param>
    /// <param name="last">Its last statement, where a view of an older migration is told of.</param>
    public static void Check(
        ReplayedMigration migration,
        SchemaState state,
        ReplayedSchemaRules rules,
        ChangeStatement last
    )
    {
        if (!migration.Database.Modules.Any(x => x.Views.Count > 0))
        {
            return;
        }

        var project = EntitiesOf(state, migration.Database.Convention);

        // What the build only warns of, it has said of the schema that the file was written from.
        foreach (var problem in project.Views.Problems.Where(x => x.IsError))
        {
            var isOfTheFile = problem.Location?.FilePath == migration.Path;

            migration.Refuse(
                isOfTheFile ? problem.Location! : last.Location,
                isOfTheFile
                    ? problem.Message
                    : $"After this migration a view that an older one made does not read what there is: {problem.Message}"
                        + " Write 'alter view' or 'drop view' in this one."
            );
        }

        foreach (var (view, other) in SharedNames(migration.Database, project))
        {
            migration.Refuse(
                last.Location,
                $"View '{view}' and '{other}' have one name in the database; give one of them another '@table'."
            );
        }

        if (migration.IsRefused)
        {
            return;
        }

        foreach (var problem in rules.NamesTakenFrom(project.Views.Views))
        {
            migration.Report(problem with { Location = last.Location });
        }
    }

    /// <summary>The views of a state, each after those that it reads.</summary>
    public static IReadOnlyList<ResolvedView> ViewsOf(
        SchemaState state,
        NamingConvention convention
    ) =>
        state.Modules.All(x => x.Views.Count == 0) ? [] : EntitiesOf(state, convention).Views.Views;

    /// <summary>The entities of a state, its views among them, each with its members.</summary>
    public static ProjectEntities EntitiesOf(SchemaState state, NamingConvention convention) =>
        EntitiesWithViews.Of(
            ModuleFunctions.DeclaredByModules(state.Modules),
            new ProjectSettings(null, null, convention, new EquatableArray<FileLink>([]))
            {
                Database = state.Database,
            },
            state.Function,
            hasNoSession: true
        );

    /// <summary>Whether <paramref name="view"/>, in place of what has its name, reads what there is in the state.</summary>
    public static bool IsRead(EntityModel view, SchemaState state, NamingConvention convention)
    {
        var modules = state
            .Modules.Select(x => x.ModuleName == view.Module ? With(x, view) : x)
            .ToList();

        return EntitiesOf(state with { Modules = modules }, convention)
            .Views.Views.Any(x => x.Module == view.Module && x.Model.Name == view.Name);
    }

    private static SchemaModel With(SchemaModel module, EntityModel view) =>
        module with
        {
            Entities = new EquatableArray<EntityModel>([
                .. module.Entities.Where(x => x.Name != view.Name),
            ]),
            Views = new EquatableArray<EntityModel>([
                .. module.Views.Where(x => x.Name != view.Name),
                view,
            ]),
        };

    private static IEnumerable<(string View, string Other)> SharedNames(
        ReplayedDatabase database,
        ProjectEntities project
    )
    {
        var taken = new Dictionary<TableRef, string>();

        foreach (var entity in database.Modules.SelectMany(x => x.Entities.Values))
        {
            foreach (var table in CollectionTables.Of(entity.Model).Prepend(entity.Model))
            {
                taken[NameOf(database.TableOf(entity.Module, table))] =
                    entity.QualifiedName.ToString();
            }
        }

        foreach (var view in project.Views.Views)
        {
            var name = $"{view.Module}.{view.Model.Name}";

            if (taken.TryGetValue(NameOf(view.Name), out var other))
            {
                yield return (name, other);
            }

            taken[NameOf(view.Name)] = name;
        }
    }

    // Whether '@table' gives it is nothing to the database.
    private static TableRef NameOf(TableRef table) => table with { IsNameExplicit = false };
}
