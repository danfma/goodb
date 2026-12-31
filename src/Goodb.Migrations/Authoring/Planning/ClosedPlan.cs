using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.DatabaseExtensions;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The whole of the next migration: what the planner writes over what the migrations give, replayed, and ended with
/// what closes the functions that moved.
/// </summary>
internal sealed class ClosedPlan
{
    // Only the replay of it is read, in which this name tells the steps of the planned migration from the others.
    private const string Planned = "planned.goml";

    private readonly IReadOnlyList<MigrationFile> _history;
    private readonly SchemaShape _project;
    private readonly NamingConvention _convention;
    private readonly IReadOnlyList<DatabaseExtension> _extensions;
    private readonly TargetDatabase _target;

    private ClosedPlan(
        IReadOnlyList<MigrationFile> history,
        SchemaShape project,
        NamingConvention convention,
        IReadOnlyList<DatabaseExtension> extensions,
        TargetDatabase target
    )
    {
        _history = history;
        _project = project;
        _convention = convention;
        _extensions = extensions;
        _target = target;
    }

    /// <param name="history">The migrations there are, which replay without an error.</param>
    /// <param name="given">What they give.</param>
    /// <param name="project">The schema of the project.</param>
    /// <param name="convention">The naming convention of the project.</param>
    /// <param name="extensions">The extensions that the project declares.</param>
    /// <param name="target">The databases that the project says its schema runs on (077).</param>
    public static MigrationPlan Of(
        IReadOnlyList<MigrationFile> history,
        SchemaState given,
        SchemaShape project,
        NamingConvention convention,
        IReadOnlyList<DatabaseExtension> extensions,
        TargetDatabase target = TargetDatabase.Every
    )
    {
        var plan = new ClosedPlan(history, project, convention, extensions, target);

        return ConversionOpenings.Planned(
                given,
                project,
                convention,
                extensions,
                target,
                plan.OpenedBy
            ) ?? plan.Over(given, opening: string.Empty);
    }

    // Null where the opening does not stand by itself, or the migration does not replay with it.
    private MigrationPlan? OpenedBy(string opening)
    {
        var opened = ReplayOf(opening);

        // A view that reads the member is written after it: what it says is judged with the whole.
        var isBroken = opened.Diagnostics.Any(x =>
            x.IsErrorBesidesTodo && x.Descriptor != DiagnosticDescriptors.StatementDoesNotFit
        );

        if (isBroken)
        {
            return null;
        }

        var plan = Over(opened.Final, opening);

        return plan.Refused.Count == 0 && Replays(plan) ? plan : null;
    }

    // The migration that starts with the opening, over the state that the opening leaves.
    private MigrationPlan Over(SchemaState state, string opening)
    {
        var written = PlanOf(opening, state, externalReadersWait: false);

        // What reads an external view over a table reads the table until a person drops it. Where that does not replay,
        // it waits for the view; where that does not either, the first is given, whose message says why.
        if (written.LeftReadersToATable && written.Refused.Count == 0 && !Replays(written))
        {
            var waiting = PlanOf(opening, state, externalReadersWait: true);

            if (waiting.Refused.Count == 0 && Replays(waiting))
            {
                written = waiting;
            }
        }

        if (written.Refused.Count > 0)
        {
            return written;
        }

        if (written.MovedFunctions.Count == 0)
        {
            return written;
        }

        var after = written.Text.Length == 0 ? state : ReplayOf(written.Text).Final;

        return MovedFunctionClosing.Of(written, after, _convention, _target);
    }

    private MigrationPlan PlanOf(string opening, SchemaState state, bool externalReadersWait)
    {
        var plan = Following(opening, state, externalReadersWait);

        return plan.Refused.Count == 0 && plan.HasDeclare
            ? WithRetypedColumns(plan, opening, state, externalReadersWait)
            : plan;
    }

    // What a 'declare' retypes is read off the replay of the plan, which is then written again with it.
    private MigrationPlan WithRetypedColumns(
        MigrationPlan plan,
        string opening,
        SchemaState state,
        bool externalReadersWait
    )
    {
        var replay = ReplayOf(plan.Text);

        // A plan that does not replay is refused by who asked for it, and has no tables to read.
        return Replays(replay)
            ? Following(
                opening,
                state,
                externalReadersWait,
                RetypedColumns.Of(replay.Steps, Planned, _convention, _target)
            )
            : plan;
    }

    private MigrationPlan Following(
        string opening,
        SchemaState state,
        bool externalReadersWait,
        IReadOnlyList<string>? retyped = null
    )
    {
        var rest = MigrationPlanner.Plan(
            state,
            _project,
            _convention,
            _extensions,
            _target,
            retyped,
            externalReadersWait
        );

        return rest with
        {
            Text = MigrationText.Joined(opening, rest.Text),
        };
    }

    private ReplayResult ReplayOf(string text) =>
        MigrationReplay.Run(
            [.. _history, MigrationParser.Parse(Planned, text)],
            _convention,
            _target
        );

    private bool Replays(MigrationPlan plan) => Replays(ReplayOf(plan.Text));

    private static bool Replays(ReplayResult replay) =>
        !replay.Diagnostics.Any(x => x.IsErrorBesidesTodo);
}
