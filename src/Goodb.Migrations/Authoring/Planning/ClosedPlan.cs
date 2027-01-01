using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration;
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

    // The name of a migration that is planned before another one.
    private const string Before = "before.goml";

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
            ) ?? plan.Over(given, WrittenStatements.None);
    }

    // Null where the opening does not stand by itself, or the migration does not replay with it.
    private MigrationPlan? OpenedBy(WrittenStatements opening)
    {
        var opened = ReplayOf(opening.Text);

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
    private MigrationPlan Over(SchemaState state, WrittenStatements opening)
    {
        var written = WithTheColumnsOfTheTables(Ordered(opening, state), opening, state);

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

    // The plan, where all that it keeps has the columns of its table. Otherwise the one in which a key waits, or the plan
    // again where that helps nobody: its replay says what is in the way, or it is refused for what it would record.
    private MigrationPlan WithTheColumnsOfTheTables(
        MigrationPlan plan,
        WrittenStatements opening,
        SchemaState state
    )
    {
        if (plan.Refused.Count > 0 || plan.Text.Length == 0)
        {
            return plan;
        }

        var replay = ReplayOf(plan.Text);
        var lost = Replays(replay) ? LostIn(replay, state) : [];

        if (Replays(replay) && lost.Count == 0)
        {
            return plan;
        }

        return WithKeysThatWait(opening, state)
            ?? plan with
            {
                Refused = [.. lost.Select(KeptWithOtherColumns)],
            };
    }

    // The plan that leaves a new key of an external entity to the next one, or null where that does not replay either, or
    // the next one would leave the key again.
    private MigrationPlan? WithKeysThatWait(WrittenStatements opening, SchemaState state)
    {
        var plan = PlanOf(opening, state, new PlanOrder { ExternalKeysWait = true });

        return
            plan.Refused.Count == 0
            && KeepsColumns(plan, state)
            && (!plan.HasKeysThatWait || IsFollowed(plan))
            ? plan
            : null;
    }

    // Whether the next migration, which is asked for once this one is done, has the key.
    private bool IsFollowed(MigrationPlan plan)
    {
        var history = _history.Append(MigrationParser.Parse(Before, plan.Text)).ToList();

        var state = MigrationReplay.Run(history, _convention, _target).Final;
        var later = new ClosedPlan(history, _project, _convention, _extensions, _target);
        var next = later.Ordered(WrittenStatements.None, state);

        return next.Refused.Count == 0 && later.KeepsColumns(next, state);
    }

    private bool KeepsColumns(MigrationPlan plan, SchemaState state)
    {
        var replay = ReplayOf(plan.Text);

        return Replays(replay) && LostIn(replay, state).Count == 0;
    }

    private IReadOnlyList<KeptColumn> LostIn(ReplayResult replay, SchemaState before) =>
        new KeptReferences(
            new ReplayedSchema(before, _convention, _target),
            StepsOf(replay),
            _convention
        ).LostIn(replay.Final);

    private MigrationPlan Ordered(WrittenStatements opening, SchemaState state)
    {
        var written = PlanOf(opening, state, default);

        // What reads an external view over a table reads the table until a person drops it. Where that does not replay,
        // it waits for the view; where that does not either, the first is given, whose message says why.
        if (!written.LeftReadersToATable || written.Refused.Count > 0 || Replays(written))
        {
            return written;
        }

        var waiting = PlanOf(opening, state, new PlanOrder { ExternalReadersWait = true });

        return waiting.Refused.Count == 0 && Replays(waiting) ? waiting : written;
    }

    private MigrationPlan PlanOf(WrittenStatements opening, SchemaState state, PlanOrder order)
    {
        var plan = Following(opening, state, order);
        var unfollowed = UnfollowedBy(plan);

        if (!unfollowed.IsEmpty)
        {
            plan = Following(opening, state, order, unfollowed);
        }

        return plan.Refused.Count == 0 && plan.HasDeclare
            ? WithRetypedColumns(plan, opening, state, order, unfollowed)
            : plan;
    }

    // What the new key of an external entity retypes is read off the replay of the plan, which is then written again.
    private UnfollowedMembers UnfollowedBy(MigrationPlan plan)
    {
        if (plan.Refused.Count > 0 || !plan.DeclaresExternals)
        {
            return UnfollowedMembers.None;
        }

        var replay = ReplayOf(plan.Text);

        return Replays(replay)
            ? UnfollowedMembers.Of(
                UnfollowedColumns.Of(StepsOf(replay), _convention, _target),
                replay.Final
            )
            : UnfollowedMembers.None;
    }

    // What a 'declare' retypes is read off the replay of the plan, which is then written again with it.
    private MigrationPlan WithRetypedColumns(
        MigrationPlan plan,
        WrittenStatements opening,
        SchemaState state,
        PlanOrder order,
        UnfollowedMembers unfollowed
    )
    {
        var replay = ReplayOf(plan.Text);

        // A plan that does not replay is refused by who asked for it, and has no tables to read.
        return Replays(replay)
            ? Following(
                opening,
                state,
                order,
                unfollowed,
                RetypedColumns.Of(replay.Steps, Planned, _convention, _target)
            )
            : plan;
    }

    private MigrationPlan Following(
        WrittenStatements opening,
        SchemaState state,
        PlanOrder order,
        UnfollowedMembers? unfollowed = null,
        IReadOnlyList<string>? retyped = null
    ) =>
        MigrationPlanner.Plan(
            state,
            _project,
            _convention,
            _extensions,
            _target,
            retyped,
            order,
            opening,
            unfollowed
        );

    private static IReadOnlyList<ReplayStep> StepsOf(ReplayResult replay) =>
        [.. replay.Steps.Where(x => x.File.Path == Planned)];

    private ReplayResult ReplayOf(string text) =>
        MigrationReplay.Run(
            [.. _history, MigrationParser.Parse(Planned, text)],
            _convention,
            _target
        );

    private bool Replays(MigrationPlan plan) => Replays(ReplayOf(plan.Text));

    private static bool Replays(ReplayResult replay) =>
        !replay.Diagnostics.Any(x => x.IsErrorBesidesTodo);

    private static DiagnosticInfo KeptWithOtherColumns(KeptColumn kept) =>
        new(
            DiagnosticDescriptors.StatementDoesNotFit,
            Location: null,
            new EquatableArray<string>([
                $"'{kept.Entity}.{kept.Member}' leaves while the key of '{kept.Target!.Name}' changes, and would be kept with the columns of the new key, which its table does not have. Make two migrations: take what leaves out of the schema first, with the key as it was, and run 'goodb migration create' again once the key has changed",
            ])
        );
}
