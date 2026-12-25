using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Status;

/// <summary>
/// Says how a database and the schema of a project stand to the migrations. It only reads: it takes no lock and creates
/// nothing, so it answers while an <c>apply</c> runs, with what is committed (031, "Commands").
/// </summary>
internal sealed class MigrationStatusReader(
    TranslatedDirectory directory,
    HistorySchema? historySchema = null
)
{
    private readonly HistorySchema _historySchema = historySchema ?? HistorySchema.Default;

    /// <param name="dataSource">The database, or null to look at the files alone.</param>
    /// <param name="project">The schema of the project, or null when there is none to compare.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async ValueTask<MigrationStatus> ReadAsync(
        IDataSource? dataSource,
        IReadOnlyList<SchemaModel>? project,
        CancellationToken cancellationToken = default
    )
    {
        var final = directory.InFileOrder.Replay.Final;

        var ofFiles = new MigrationStatus
        {
            Kept = KeptOf(final),
            Drift = project is null ? [] : DriftOf(final, project),
            IsDriftLookedAt = project is not null,
        };

        return dataSource is null
            ? ofFiles
            : await WithDatabaseAsync(ofFiles, dataSource, cancellationToken).ConfigureAwait(false);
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

        var reading = await HistoryTable
            .Of(session, _historySchema)
            .ReadAsync(session, cancellationToken)
            .ConfigureAwait(false);

        var looked = ofFiles with { IsDatabaseLookedAt = true };

        // Nothing is to be said of what is pending over a history that cannot be read.
        if (reading.Refusal is not null)
        {
            return looked with { Divergences = [reading.Refusal] };
        }

        var sequence = directory.Sequence;
        var recorded = reading.Records.Select(x => x.Name).ToHashSet();
        var disagreements = MigrationApplier.Disagreements(sequence, reading.Records).ToList();

        var lacking = sequence.Migrations.Where(x => !recorded.Contains(x.File.Name)).ToList();
        var pending = lacking.Select(x => x.File.Label).ToList();

        // What 'apply' would say of them: that one has no SQL here, or that something of it does not run here.
        IReadOnlyList<string> said =
        [
            .. lacking.Select(x => x.Unwritable?.Message).OfType<string>(),
            .. lacking.SelectMany(x => x.Notes),
        ];

        // The order of a database is replayed only when each of its rows has its file.
        if (disagreements.Count > 0)
        {
            return looked with { Pending = pending, Divergences = disagreements, Warnings = said };
        }

        var plan = directory.PendingAfter(reading.Records);

        return looked with
        {
            Pending = pending,
            Divergences = plan.Refusal is null ? [] : [plan.Refusal],
            Warnings = [.. plan.Warnings, .. said],
        };
    }

    // Kept things are left out: they are in no schema of a project.
    private IReadOnlyList<string> DriftOf(SchemaState final, IReadOnlyList<SchemaModel> project)
    {
        var identities = project
            .SelectMany(module =>
                module.Entities.Select(entity => (module.ModuleName, EntityName: entity.Name))
            )
            .Select((x, i) => new EntityIdentity(x.ModuleName, x.EntityName, i))
            .ToList();

        var meant = new SchemaState(project, [], [], []) { Identities = identities };
        var given = final with { Columns = [], Entities = [], KeptModules = [] };

        return SchemaOutline.Differences(
            SchemaOutline.Of(meant, directory.Convention),
            SchemaOutline.Of(given, directory.Convention)
        );
    }

    private static IReadOnlyList<string> KeptOf(SchemaState state) =>
        [
            .. state.KeptModules.Select(x => $"module {x.Name}, since {x.Since}"),
            .. state.Entities.Select(x => $"entity {x.Module}.{x.Entity.Name}, since {x.Since}"),
            .. state.Columns.Select(x =>
                $"column {x.Column} of {x.Module}.{x.Entity} (member {x.Member}), since {x.Since}"
            ),
        ];
}
