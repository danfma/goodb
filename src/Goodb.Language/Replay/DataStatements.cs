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

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// Judges the data statements of a replay by the rules of a mutation, each against the schema as it is at its line
/// (031, "Data statements"), and plans those that pass.
/// </summary>
internal sealed class DataStatements(ReplayedDatabase database, ReplayedSchemaRules rules)
{
    // Kept while nothing changes the schema, which a run of data statements does not.
    private ProjectEntities? _entities;

    // The entities found complete, of the schema as it is.
    private readonly HashSet<ReplayedEntity> _complete = [];

    public void SchemaChanged()
    {
        _entities = null;
        _complete.Clear();
    }

    /// <summary>The statement planned, or null after reporting why it is none.</summary>
    public PlannedData? Judge(
        ReplayedMigration migration,
        DataStatement statement,
        SchemaState state
    )
    {
        _entities ??= new ProjectEntities(
            state.Modules,
            new ProjectSettings(null, null, database.Convention, new EquatableArray<FileLink>([]))
        );

        var command = statement.Command;
        var module = migration.Scope ?? OnlyModuleOf(state);
        var root = RootOf(command.RootEntity, module);

        if (root is not null && !_complete.Contains(root))
        {
            if (!rules.CheckReached(migration, root))
            {
                return null;
            }

            _complete.Add(root);
        }

        var judged = MutationJudge.Judge(
            new CommandFile(
                module,
                migration.Path,
                new EquatableArray<CommandModel>([command]),
                new EquatableArray<DiagnosticInfo>([])
            ),
            _entities
        );

        var fits = Report(migration, judged.Diagnostics, command, root);

        if (!fits || judged.Mutations is not [var mutation])
        {
            return null;
        }

        return IsWritable(migration, statement, mutation.Terminal)
            ? new PlannedData(statement, mutation.Terminal)
            : null;
    }

    private static string OnlyModuleOf(SchemaState state) =>
        state.Modules.Count == 1 ? state.Modules[0].ModuleName : ModuleNames.UnnamedModule;

    private ReplayedEntity? RootOf(string name, string module) =>
        _entities!.Meant(name, module) is { } declared
        && database.Module(declared.Module) is { } found
        && found.Entities.TryGetValue(declared.Model.Name, out var entity)
            ? entity
            : null;

    // Every error of a mutation is ORM239 here, at its place; the first says also where a name it misses went.
    private bool Report(
        ReplayedMigration migration,
        IReadOnlyList<DiagnosticInfo> diagnostics,
        CommandModel command,
        ReplayedEntity? root
    )
    {
        var gone = WhereItWent(command, root);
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

            Report(migration, diagnostic.Location ?? command.RootLocation!, message);
        }

        return fits;
    }

    private static void Report(
        ReplayedMigration migration,
        LocationInfo location,
        string message
    ) =>
        migration.Report(
            new DiagnosticInfo(
                DiagnosticDescriptors.DataStatementDoesNotCompile,
                location,
                new EquatableArray<string>([message])
            )
        );

    // The last statement that took the entity, or a member the command names, from where it was.
    private string? WhereItWent(CommandModel command, ReplayedEntity? root)
    {
        if (root is null)
        {
            return database
                .Gone.Where(x => x.Key.Entity == command.RootEntity)
                .Select(x => $"'{command.RootEntity}': {x.Value}")
                .FirstOrDefault();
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
            .Where(x => !HasMember(root.Model, x) && root.Traces.ContainsKey(x))
            .Select(x => $"'{x}': {root.Traces[x]}")
            .FirstOrDefault();
    }

    private static bool HasMember(EntityModel entity, string name) =>
        entity.Properties.Any(x => x.Name == name) || entity.References.Any(x => x.Name == name);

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
}
