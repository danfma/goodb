using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Authoring;
using Goodb.Migrations.Files;
using Goodb.Migrations.Functions;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Status;

/// <summary>
/// Says how a database and the schema of a project stand to the migrations. It only reads: it takes no lock and creates
/// nothing, so it answers while an <c>apply</c> runs, with what is committed (031, "Commands").
/// </summary>
internal sealed class MigrationStatusReader(
    ReadableDirectory directory,
    IMigrationDatabase database,
    HistorySchema? historySchema = null,
    string? migrationsDirectory = null
)
{
    private readonly HistorySchema _historySchema = historySchema ?? HistorySchema.Default;

    /// <summary>The databases that the project says its schema runs on (077).</summary>
    public TargetDatabase Target { get; init; }

    /// <param name="dataSource">The database, or null to look at the files alone.</param>
    /// <param name="project">The schema files of the project, or null when there are none to compare.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async ValueTask<MigrationStatus> ReadAsync(
        IDataSource? dataSource,
        IReadOnlyList<SchemaSource>? project,
        CancellationToken cancellationToken = default
    )
    {
        var ofFiles = OfFiles(project);

        if (dataSource is null)
        {
            return ofFiles;
        }

        var looked = await WithDatabaseAsync(ofFiles, dataSource, cancellationToken)
            .ConfigureAwait(false);

        return project is null
            ? looked
            : looked with
            {
                Warnings =
                [
                    .. looked.Warnings,
                    .. await NotPureFunctionsAsync(dataSource, project, cancellationToken)
                        .ConfigureAwait(false),
                ],
                MissingFunctions =
                    await MissingFunctionsAsync(dataSource, project, cancellationToken)
                        .ConfigureAwait(false)
                    ?? [],
            };
    }

    /// <summary>
    /// The functions of the database that the project declares and the database does not have; null when the files of
    /// the project cannot be read as one schema.
    /// </summary>
    public async ValueTask<IReadOnlyList<string>?> MissingFunctionsAsync(
        IDataSource dataSource,
        IReadOnlyList<SchemaSource> project,
        CancellationToken cancellationToken = default
    )
    {
        var declared = FunctionsOfProject.Of(project, Target);

        if (declared is null or [])
        {
            return declared is null ? null : [];
        }

        await using var session = await dataSource
            .OpenAsync(cancellationToken)
            .ConfigureAwait(false);

        return await database
            .FunctionsOf(session)
            .MissingAsync(declared, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// What is said of each <c>@pure</c> function of the project that the database has as one that may give another value at
    /// each call (111); nothing when the files of the project cannot be read as one schema.
    /// </summary>
    public async ValueTask<IReadOnlyList<string>> NotPureFunctionsAsync(
        IDataSource dataSource,
        IReadOnlyList<SchemaSource> project,
        CancellationToken cancellationToken = default
    )
    {
        var declared = FunctionsOfProject.Of(project, Target);

        if (declared?.Any(x => x.Function.IsPure) != true)
        {
            return [];
        }

        await using var session = await dataSource
            .OpenAsync(cancellationToken)
            .ConfigureAwait(false);

        return await database
            .FunctionsOf(session)
            .NotPureAsync(declared, cancellationToken)
            .ConfigureAwait(false);
    }

    // What 'create' would write itself, so that there is drift exactly when it would write something.
    private MigrationStatus OfFiles(IReadOnlyList<SchemaSource>? project)
    {
        var status = new MigrationStatus { Kept = KeptOf(directory.Replayed.Final) };

        if (project is null)
        {
            return status;
        }

        var proposal = MigrationProposal.Of(
            directory.Given,
            new MigrationRequest(project, FreeName()) { Target = Target }
        );

        var isLookedAt = !proposal.Diagnostics.Any(x => x.IsError);

        return status with
        {
            Drift = proposal.File is { } file
                ? file.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                : [],
            IsDriftLookedAt = isLookedAt,
            ProjectProblems = isLookedAt ? [] : proposal.Diagnostics,
        };
    }

    // A name that no migration has: who asks for the status chose none that could clash.
    private string FreeName()
    {
        var taken = directory.Files.Select(x => x.FileName.Name.Value).ToHashSet();
        var name = "status";

        while (taken.Contains(name))
        {
            name += "_";
        }

        return name;
    }

    private async ValueTask<MigrationStatus> WithDatabaseAsync(
        MigrationStatus ofFiles,
        IDataSource dataSource,
        CancellationToken cancellationToken
    )
    {
        await using var session = await dataSource
            .OpenAsync(cancellationToken)
            .ConfigureAwait(false);

        var reading = await database
            .HistoryOf(session, _historySchema)
            .ReadAsync(session, cancellationToken)
            .ConfigureAwait(false);

        var looked = ofFiles with { IsDatabaseLookedAt = true };

        // Nothing is to be said of what is pending over a history that cannot be read.
        if (reading.Refusal is not null)
        {
            return looked with { Divergences = [reading.Refusal] };
        }

        var prepared = PreparedDirectory.Of(directory, database);
        var sequence = prepared.Sequence;
        var recorded = reading.Records.Select(x => x.Name).ToHashSet();
        var disagreements = HistoryAgreement.Disagreements(sequence, reading.Records).ToList();

        var lacking = sequence.Migrations.Where(x => !recorded.Contains(x.File.Name)).ToList();
        var pending = lacking.Select(x => x.File.Label).ToList();

        // What 'apply' would say of them: that one has no SQL here, or that something of it does not run here.
        IReadOnlyList<string> said =
        [
            // A 'todo' is one reason, whatever the number of migrations it keeps from running.
            .. lacking.Select(x => x.Unwritable?.Message).OfType<string>().Distinct(),
            .. lacking.SelectMany(x => x.Notes),
        ];

        // The order of a database is replayed only when each of its rows has its file.
        if (disagreements.Count > 0)
        {
            return looked with { Pending = pending, Divergences = disagreements, Warnings = said };
        }

        var plan = prepared.PendingAfter(reading.Records);

        var externals = sequence.Externals.Before(plan.Migrations).All;

        var external = await ExternalTableCheck
            .RefusalAsync(database.TablesOf(session), externals, cancellationToken)
            .ConfigureAwait(false);

        var unheldReads = new List<string>();

        foreach (var view in externals.Where(x => x.Table.External!.IsView))
        {
            unheldReads.AddRange(
                await database
                    .ViewsOf(session)
                    .UnheldReadsAsync(view.Table.Table, cancellationToken)
                    .ConfigureAwait(false)
            );
        }

        // Of the migrations that the database has: what is pending is not there yet.
        var review = plan.Refusal is null
            ? await SchemaReview
                .OfAsync(
                    session,
                    prepared,
                    [.. reading.Records.Select(x => x.Name)],
                    new ScriptCommand(database.Name, _historySchema, migrationsDirectory),
                    cancellationToken,
                    compareIndexConditions: true
                )
                .ConfigureAwait(false)
            : SchemaReview.None;

        var lackingTables =
            review.Tables.Lacking.Count > 0
                ? MigrationRefusal.Of(
                    DiagnosticDescriptors.TableLacking,
                    string.Join('\n', review.Tables.Lacking)
                )
                : null;

        var unheld =
            review.Policies.Lacking.Count > 0
                ? MigrationRefusal.Of(
                    DiagnosticDescriptors.PolicyLacking,
                    string.Join('\n', review.Policies.Lacking)
                )
                : null;

        var unindexed =
            review.Indexes.Differing.Count > 0
                ? MigrationRefusal.Of(
                    DiagnosticDescriptors.IndexDiffers,
                    string.Join('\n', review.Indexes.Differing)
                )
                : null;

        var foreignKeyRule =
            review.ForeignKeys.Mismatched.Count > 0
                ? MigrationRefusal.Of(
                    DiagnosticDescriptors.ForeignKeyRuleDiffers,
                    string.Join('\n', review.ForeignKeys.Mismatched)
                )
                : null;

        var otherConstraints = review
            .Constraints.Missing.Concat(review.Indexes.DifferingRules)
            .Concat(review.Defaults.Differing)
            .ToList();

        var lackingConstraints =
            otherConstraints.Count > 0
                ? MigrationRefusal.Of(
                    DiagnosticDescriptors.ConstraintLacking,
                    string.Join('\n', otherConstraints)
                )
                : null;

        var otherViews =
            review.Views.Differing.Count > 0
                ? MigrationRefusal.Of(
                    DiagnosticDescriptors.ViewDiffers,
                    string.Join('\n', review.Views.Differing)
                )
                : null;

        var overRowSecurity =
            review.Views.OverRowSecurity.Count > 0
                ? MigrationRefusal.Of(
                    DiagnosticDescriptors.RowSecurityUnderMaterializedView,
                    string.Join('\n', review.Views.OverRowSecurity)
                )
                : null;

        IEnumerable<MigrationRefusal?> divergences =
        [
            plan.Refusal,
            external,
            lackingTables,
            unheld,
            unindexed,
            foreignKeyRule,
            lackingConstraints,
            otherViews,
            overRowSecurity,
        ];

        return looked with
        {
            Pending = pending,
            Divergences = [.. divergences.OfType<MigrationRefusal>()],
            Warnings =
            [
                .. plan.Warnings,
                .. said,
                .. review.Tables.Warnings,
                .. review.Policies.Warnings,
                .. review.Indexes.Warnings,
                .. review.ForeignKeys.Warnings,
                .. review.Constraints.Warnings,
                .. review.Defaults.Warnings,
                .. review.Views.Warnings,
                .. unheldReads,
            ],
        };
    }

    private static IReadOnlyList<string> KeptOf(SchemaState state) =>
        [
            .. state.KeptModules.Select(x => $"module {x.Name}, since {x.Since}"),
            .. state
                .Extensions.Where(x => x.KeptSince is not null)
                .Select(x => $"extension {x.Name}, since {x.KeptSince}"),
            .. state.Entities.Select(x => $"entity {x.Module}.{x.Entity.Name}, since {x.Since}"),
            .. state.Columns.Select(x =>
                $"column {string.Join(", ", x.Parts.Select(y => y.Column))} of {x.Module}.{x.Entity} "
                + $"(member {x.Member}), since {x.Since}"
            ),
        ];
}
