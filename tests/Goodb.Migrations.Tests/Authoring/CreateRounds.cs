using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Planning;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>
/// The migrations of one project, a <c>create</c> at a time, each held to the check the design stands on: the file
/// replays, and what the replay then differs in from the schema is what the file says it does not write.
/// </summary>
internal sealed class CreateRounds
{
    private readonly List<string> _migrations = [];

    private SchemaState _state = SchemaState.Empty;

    public CreateRounds() { }

    /// <summary>A project that already has a migration.</summary>
    public CreateRounds(string migration)
    {
        _migrations.Add(migration);
        _state = Schemas.Replayed(migration);
    }

    /// <summary>What the migrations written so far give.</summary>
    public SchemaState State => _state;

    /// <summary>The migrations written so far.</summary>
    public IReadOnlyList<string> Migrations => _migrations;

    /// <summary>Writes the migration to that schema; the problem with it, or null.</summary>
    public string? Create(DeclaredSchema project)
    {
        var target = SchemaShape.Of(project.Modules, NamingConvention.SnakeCase);
        var plan = Planned(target);

        if (plan.Refused.Count > 0)
        {
            return "Refused: " + string.Join("\n", plan.Refused.Select(x => x.Message));
        }

        if (plan.Text.Length == 0)
        {
            return Left(project, target, plan);
        }

        _migrations.Add(plan.Text);

        var replay = MigrationReplay.Run(History(), NamingConvention.SnakeCase);

        var errors = replay.Diagnostics.Where(x => x.Descriptor.Id != "ORM237").ToList();

        if (errors.Count > 0)
        {
            return "Replay: " + string.Join("\n", errors.Select(x => x.Message));
        }

        _state = replay.Final;

        var again = Planned(target);

        // A file that leaves nothing out leaves nothing for a second create. One with a 'todo;' is refused until a
        // person has written what it says, and what was blocked may then be written.
        if (plan.Unwritten.Count == 0 && again.Text.Length > 0)
        {
            return "A second create writes:\n" + again.Text;
        }

        return Left(project, target, plan);
    }

    private MigrationPlan Planned(SchemaShape target) =>
        ClosedPlan.Of(History(), _state, target, NamingConvention.SnakeCase, []);

    private IReadOnlyList<MigrationFile> History() =>
        [
            .. _migrations.Select(
                (x, i) => MigrationParser.Parse($"migrations/{i + 1:D4}_m.goml", x)
            ),
        ];

    private string? Left(DeclaredSchema project, SchemaShape target, MigrationPlan plan)
    {
        var difference = SchemaDifference.Between(
            SchemaShape.Of(_state.Modules, NamingConvention.SnakeCase),
            target,
            [.. project.Modules.Select(x => x.ModuleName)]
        );

        if (plan.Unwritten.Count > 0 && !plan.Text.Contains("todo", StringComparison.Ordinal))
        {
            return "Unwritten without a todo: " + string.Join(", ", plan.Unwritten);
        }

        // A module is left as it was only for an entity of it that is.
        var modules = difference
            .NewModules.Concat(difference.GoneModules)
            .Where(x => !x.Entities.All(y => plan.Unwritten.Contains(y.QualifiedName)))
            .Concat(
                difference
                    .MovedModules.Select(x => x.After)
                    .Where(x => !plan.UnmovedModules.Contains(x.Name))
            )
            .Select(x => "module " + x.Name)
            .ToList();

        var left = difference
            .NewEntities.Concat(difference.GoneEntities)
            .Concat(difference.ChangedEntities.Select(x => x.After))
            .Select(x => x.QualifiedName)
            .Where(x => !plan.Unwritten.Contains(x))
            .Select(x => x.ToString())
            .Concat(modules)
            .ToList();

        return left.Count == 0 ? null : "Left without a word: " + string.Join(", ", left);
    }

    public static DeclaredSchema Read(IEnumerable<(string Path, string Text)> files) =>
        DeclaredSchema.Read(
            [.. files.Select(x => new SchemaSource(x.Path, x.Text, "snake_case"))],
            NamingConvention.SnakeCase
        );
}
