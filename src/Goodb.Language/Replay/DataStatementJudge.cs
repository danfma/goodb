using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Views;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// Judges the data statements of a replay by the rules of a mutation, each against the schema as it is at its line
/// (031, "Data statements"), and plans those that pass.
/// </summary>
internal sealed class DataStatementJudge(ReplayedDatabase database, ReplayedSchemaRules rules)
{
    // Whether each entity asked about is complete, in the schema as it is: what one lacks is told once.
    private readonly Dictionary<ReplayedEntity, bool> _complete = new();

    // Kept while nothing changes the schema, which a run of data statements does not.
    private ProjectEntities? _entities;

    public void SchemaChanged()
    {
        _entities = null;
        _complete.Clear();
    }

    /// <summary>The one translation of the statement, that of a mutation; null after reporting why there is none.</summary>
    public PlannedMutation? Judge(
        ReplayedMigration migration,
        DataStatement statement,
        SchemaState state
    )
    {
        var entities = EntitiesOf(state);
        var command = statement.Command;
        var module = migration.Scope ?? OnlyModuleOf(state);
        var root = RootOf(command.RootEntity, module, entities);

        if (root is not null && !IsComplete(migration, root))
        {
            return null;
        }

        // One whose query does not fit what there is at this line has no members, and no rule of a mutation is asked of it.
        if (
            entities.Meant(command.RootEntity, module) is
            { Model: { IsView: true, LacksMembers: true } view }
        )
        {
            Report(migration, command.RootLocation!, MutationJudge.NeverWritten(view));

            return null;
        }

        var judged = Judged(migration, command, module, entities);
        var fits = Report(migration, judged.Diagnostics, command, module, root);

        if (!fits)
        {
            return null;
        }

        // A statement left out in silence would be a migration applied in part.
        if (judged.Mutations is not [var mutation])
        {
            throw new System.InvalidOperationException(
                $"The data statement at {statement.Location} has neither a plan nor an error."
            );
        }

        if (DefaultLeftToTheSession(mutation.Terminal) is { } member)
        {
            Report(
                migration,
                command.RootLocation!,
                $"'{member.Name}' has '{member.Default!.Session!.Value.Written}' as its default, "
                    + $"and a migration has no session; assign '{member.Name}'"
            );

            return null;
        }

        return
            !WritesCollectionTables(migration, statement, mutation.Terminal)
            && IsWritable(migration, statement, mutation.Terminal)
            ? mutation
            : null;
    }

    private ProjectEntities EntitiesOf(SchemaState state) =>
        _entities ??= EntitiesWithViews.Of(
            ModuleFunctions.DeclaredByModules(state.Modules),
            new ProjectSettings(null, null, database.Convention, new EquatableArray<FileLink>([]))
            {
                Database = database.Target,
            },
            // A statement calls no function that is written in it; its defaults find theirs at this line, and so do the views.
            state.Function,
            hasNoSession: true,
            viewsAloneCall: true
        );

    private ReplayedEntity? RootOf(string name, string module, ProjectEntities entities) =>
        entities.Meant(name, module) is { } declared
        && database.Module(declared.Module) is { } found
        && found.Entities.TryGetValue(declared.Model.Name, out var entity)
            ? entity
            : null;

    // Whether the entity and all it reaches by references can be planned over.
    private bool IsComplete(ReplayedMigration migration, ReplayedEntity root)
    {
        if (_complete.TryGetValue(root, out var known))
        {
            return known;
        }

        var isComplete = rules.CheckReached(migration, root);
        _complete.Add(root, isComplete);

        return isComplete;
    }

    private static JudgedMutations Judged(
        ReplayedMigration migration,
        CommandModel command,
        string module,
        ProjectEntities entities
    ) =>
        MutationJudge.Judge(
            new CommandFile(
                module,
                migration.Path,
                new EquatableArray<CommandModel>([command]),
                new EquatableArray<DiagnosticInfo>([])
            ),
            entities
        );

    // Every error of a mutation is ORM239 here, at its place; the first says also where a name it misses went.
    private bool Report(
        ReplayedMigration migration,
        IReadOnlyList<DiagnosticInfo> diagnostics,
        CommandModel command,
        string module,
        ReplayedEntity? root
    )
    {
        var gone = WhereItWent(command, module, root);
        var fits = true;

        foreach (var diagnostic in diagnostics)
        {
            if (!diagnostic.IsError)
            {
                migration.Report(diagnostic);

                continue;
            }

            var message =
                fits && gone is not null ? $"{diagnostic.Message}; {gone}" : diagnostic.Message;

            fits = false;

            if (diagnostic.Descriptor == DiagnosticDescriptors.UnknownFunction)
            {
                message += "; " + ReasonsOfNoCall.NotDeclaredInAMigration;
            }

            Report(
                migration,
                diagnostic.Location ?? command.RootLocation!,
                message,
                IsRemovedReferenceForm(diagnostic.Descriptor)
            );
        }

        return fits;
    }

    // The last statement that took the entity, or a member the command names, from where it was.
    private string? WhereItWent(CommandModel command, string module, ReplayedEntity? root)
    {
        if (root is null)
        {
            return WhereTheEntityWent(command.RootEntity, module);
        }

        var members = command
            .Assignments.Select(x => x.Column)
            .Concat(
                command
                    .Filters.SelectMany(x => x.Condition.DescendantsAndSelf())
                    .OfType<NameExpression>()
                    .Where(x => x.ReadsMemberOf(command.Alias))
                    .Select(x => x.Segments[1].Text)
            );

        return members
            .Where(x => !root.Model.Has(x) && root.Traces.ContainsKey(x))
            .Select(x => $"'{x}': {root.Traces[x]}")
            .FirstOrDefault();
    }

    private static string OnlyModuleOf(SchemaState state) =>
        state.Modules.Count == 1 ? state.Modules[0].ModuleName : ModuleNames.UnnamedModule;

    // That of the module in force; else the one of that name in another module, told with its module.
    private string? WhereTheEntityWent(string name, string module)
    {
        if (database.Gone.TryGetValue(QualifiedEntityName.From(module, name), out var here))
        {
            return $"'{name}': {here}";
        }

        var others = database.Gone.Where(x => x.Key.Entity == name).ToList();

        return others is [var only] ? $"'{only.Key}': {only.Value}" : null;
    }

    private static PropertyModel? DefaultLeftToTheSession(PlannedCommand planned) =>
        planned.Omitted.BySchema.FirstOrDefault(x => x.Default?.Session is not null);

    // A collection with a table (048) takes statements of its own for each row, which a migration does not run.
    private static bool WritesCollectionTables(
        ReplayedMigration migration,
        DataStatement statement,
        PlannedCommand planned
    )
    {
        if (planned.Collections.Count == 0)
        {
            return false;
        }

        var written = string.Join(", ", planned.Collections.Select(x => $"'{x.Member}'"));

        Report(
            migration,
            statement.Location,
            $"a data statement does not write a collection with a table of its own ({written}); write it with 'sql'"
        );

        return true;
    }

    // A statement is text, which cannot hold the character that ends one, nor half of a character.
    private static bool IsWritable(
        ReplayedMigration migration,
        DataStatement statement,
        PlannedCommand planned
    )
    {
        if (planned.Binds.All(x => IsText(TextOf(x.Input))))
        {
            return true;
        }

        Report(
            migration,
            statement.Location,
            "a text with the character U+0000, or with half of a surrogate pair, cannot stand in a statement"
        );

        return false;
    }

    private static string TextOf(SqlInput input) =>
        input switch
        {
            TextConstant x => x.Text,
            CharConstant x => x.Value.ToString(),
            ElementInput x => TextOf(x.Value),
            MapKeyInput x => TextOf(x.Value),
            MapValueInput x => TextOf(x.Value),
            _ => string.Empty,
        };

    private static bool IsText(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (
                text[i] == '\0'
                || char.IsLowSurrogate(text[i])
                || (
                    char.IsHighSurrogate(text[i])
                    && !(i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                )
            )
            {
                return false;
            }

            if (char.IsHighSurrogate(text[i]))
            {
                i++;
            }
        }

        return true;
    }

    private static bool IsRemovedReferenceForm(DiagnosticDescriptor descriptor) =>
        descriptor == DiagnosticDescriptors.ReferenceComparedWithPlainValue
        || descriptor == DiagnosticDescriptors.IncompatibleKeyTypes
        || descriptor == DiagnosticDescriptors.SeveralColumnsForOneValue;

    private static void Report(
        ReplayedMigration migration,
        LocationInfo location,
        string message,
        bool isRemovedForm = false
    ) =>
        migration.Report(
            new DiagnosticInfo(
                DiagnosticDescriptors.DataStatementDoesNotCompile,
                location,
                new EquatableArray<string>([message])
            )
            {
                MarksRemovedMigrationForm = isRemovedForm,
            }
        );
}
