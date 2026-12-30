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
    // Only the replay of it is read, which does not look at the name of the file.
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
        var plan = MigrationPlanner.Plan(given, project, convention, extensions, target);

        if (plan.Refused.Count > 0)
        {
            return plan;
        }

        // What a 'declare' retypes is read off the replay of it, and then written over it.
        if (plan.HasDeclare)
        {
            var replay = ReplayOf(plan.Text);

            // A plan that does not replay is refused by who asked for it, and has no tables to read.
            if (!replay.Diagnostics.Any(x => x.IsErrorBesidesTodo))
            {
                var retyped = RetypedColumns.Of(replay.Steps, Planned, convention, target);

                plan = MigrationPlanner.Plan(
                    given,
                    project,
                    convention,
                    extensions,
                    target,
                    retyped
                );
            }
        }

        if (plan.MovedFunctions.Count == 0)
        {
            return plan;
        }

        var after = plan.Text.Length == 0 ? given : ReplayOf(plan.Text).Final;

        return MovedFunctionClosing.Of(plan, after, convention, target);

        ReplayResult ReplayOf(string text) =>
            MigrationReplay.Run(
                [.. history, MigrationParser.Parse(Planned, text)],
                convention,
                target
            );
    }
}
