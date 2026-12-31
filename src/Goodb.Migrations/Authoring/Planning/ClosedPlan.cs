using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.DatabaseExtensions;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The whole of the next migration: what the planner writes over what the migrations give, replayed, and ended with
/// what closes the functions that moved.
/// </summary>
internal static class ClosedPlan
{
    // Only the replay of it is read, in which this name tells the steps of the planned migration from the others.
    private const string Planned = "planned.goml";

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
        var written = PlanOf(externalReadersWait: false);

        // What reads an external view over a table reads the table until a person drops it. Where that does not replay,
        // it waits for the view; where that does not either, the first is given, whose message says why.
        if (written.LeftReadersToATable && written.Refused.Count == 0 && !Replays(written))
        {
            var waiting = PlanOf(externalReadersWait: true);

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

        var after = written.Text.Length == 0 ? given : ReplayOf(written.Text).Final;

        return MovedFunctionClosing.Of(written, after, convention, target);

        MigrationPlan PlanOf(bool externalReadersWait)
        {
            var plan = MigrationPlanner.Plan(
                given,
                project,
                convention,
                extensions,
                target,
                externalReadersWait: externalReadersWait
            );

            return plan.Refused.Count == 0 && plan.HasDeclare
                ? WithRetypedColumns(plan, externalReadersWait)
                : plan;
        }

        // What a 'declare' retypes is read off the replay of the plan, which is then written again with it.
        MigrationPlan WithRetypedColumns(MigrationPlan planned, bool externalReadersWait)
        {
            var replay = ReplayOf(planned.Text);

            // A plan that does not replay is refused by who asked for it, and has no tables to read.
            if (replay.Diagnostics.Any(x => x.IsErrorBesidesTodo))
            {
                return planned;
            }

            var retyped = RetypedColumns.Of(replay.Steps, Planned, convention, target);

            return MigrationPlanner.Plan(
                given,
                project,
                convention,
                extensions,
                target,
                retyped,
                externalReadersWait
            );
        }

        bool Replays(MigrationPlan planned) =>
            !ReplayOf(planned.Text).Diagnostics.Any(x => x.IsErrorBesidesTodo);

        ReplayResult ReplayOf(string text) =>
            MigrationReplay.Run(
                [.. history, MigrationParser.Parse(Planned, text)],
                convention,
                target
            );
    }
}
