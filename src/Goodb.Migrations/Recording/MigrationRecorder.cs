using System.Globalization;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Files;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.Migrations.Recording;

/// <summary>What was recorded, or forgotten, without running anything.</summary>
/// <param name="Migrations">The migrations, as their labels or names.</param>
/// <param name="Refusal">Why the history was not touched, or null.</param>
internal sealed record RecordingReport(IReadOnlyList<string> Migrations, MigrationRefusal? Refusal)
{
    /// <summary>What who asked has to know.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>
/// Writes to the history of a database what no run of a migration does: <c>baseline</c> and <c>mark</c> (031). Each
/// holds the lock of the database, and writes in one transaction.
/// </summary>
/// <param name="prepared">The migrations, prepared for the database that records them.</param>
/// <param name="dataSource">The way to it.</param>
/// <param name="toolVersion">What the history says that recorded.</param>
/// <param name="historySchema">The schema of the history; the default one when not given.</param>
/// <param name="migrationsDirectory">The directory as it was named by who asked, or null for the default one.</param>
internal sealed class MigrationRecorder(
    PreparedDirectory prepared,
    IDataSource dataSource,
    string toolVersion,
    HistorySchema? historySchema = null,
    string? migrationsDirectory = null
)
{
    private readonly HistorySchema _historySchema = historySchema ?? HistorySchema.Default;
    private readonly IMigrationDatabase _database = prepared.Database;
    private readonly ReadableDirectory _directory = prepared.Directory;

    private readonly ScriptCommand _script = new(
        prepared.Database.Name,
        historySchema ?? HistorySchema.Default,
        migrationsDirectory
    );

    /// <summary>
    /// Records as applied the migrations up to <paramref name="through"/>, for a database that has their tables.
    /// </summary>
    /// <param name="through">The number of the last of them; the first migration when not given.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async ValueTask<RecordingReport> BaselineAsync(
        int? through = null,
        CancellationToken cancellationToken = default
    )
    {
        var last =
            through ?? (_directory.Files.Count > 0 ? _directory.Files[0].FileName.Number : null);

        if (last is null || _directory.Files.All(x => x.FileName.Number != last))
        {
            return Refused(
                last is null ? "There is no migration." : $"There is no migration {last}."
            );
        }

        var recorded = _directory.Files.Where(x => x.FileName.Number <= last).ToList();

        if (BarredFrom(recorded) is { } barred)
        {
            return new RecordingReport([], barred);
        }

        await using var held = await _database
            .LockAsync(dataSource, cancellationToken)
            .ConfigureAwait(false);

        var history = _database.HistoryOf(held.Session, _historySchema);

        var reading = await history
            .ReadAsync(held.Session, cancellationToken)
            .ConfigureAwait(false);

        if (reading.Refusal is not null)
        {
            return new RecordingReport([], reading.Refusal);
        }

        if (reading.Records.Count > 0)
        {
            return Refused(
                $"{reading.Records[0].Name.Value} is already recorded: a baseline is for a database without history."
            );
        }

        var external = await ExternalTableCheck
            .RefusalAsync(
                _database.TablesOf(held.Session),
                prepared.ExternalTablesBefore(LackedBeyond(recorded)),
                cancellationToken
            )
            .ConfigureAwait(false);

        if (external is not null)
        {
            return new RecordingReport(
                [],
                external with
                {
                    Message = external.Message + "\nNothing was recorded.",
                }
            );
        }

        var findings = await LookForAsync(held.Session, recorded, cancellationToken)
            .ConfigureAwait(false);

        if (findings.Missing.Count > 0)
        {
            return Refused(
                "Nothing was recorded, because the database does not have:\n  "
                    + string.Join("\n  ", findings.Missing)
            );
        }

        await RecordAsync(held.Session, history, recorded, RecordedBy.Baseline, cancellationToken)
            .ConfigureAwait(false);

        var notRun = recorded
            .Where(x => x.File.Statements.Any(s => s is SqlBlock or Declare))
            .Select(x => $"The 'sql' of {x.FileName.Label} did not run.")
            .Concat(
                recorded
                    .Where(x => x.File.Statements.Any(s => s is DataStatement))
                    .Select(x => $"The data statements of {x.FileName.Label} did not run.")
            );

        return new RecordingReport([.. recorded.Select(x => x.FileName.Label)], null)
        {
            Notes = [.. findings.Notes, .. PoliciesLacking(findings.Lacking, recorded), .. notRun],
        };
    }

    /// <summary>Records one migration as applied, without running it and without looking at the database.</summary>
    /// <param name="migration">Its number, name or label.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async ValueTask<RecordingReport> MarkAppliedAsync(
        string migration,
        CancellationToken cancellationToken = default
    )
    {
        var found = FileOf(migration);

        if (found is null)
        {
            return Refused($"There is no migration '{migration}'.");
        }

        if (BarredFrom([found]) is { } barred)
        {
            return new RecordingReport([], barred);
        }

        await using var held = await _database
            .LockAsync(dataSource, cancellationToken)
            .ConfigureAwait(false);

        var history = _database.HistoryOf(held.Session, _historySchema);

        var reading = await history
            .ReadAsync(held.Session, cancellationToken)
            .ConfigureAwait(false);

        if (reading.Refusal is not null)
        {
            return new RecordingReport([], reading.Refusal);
        }

        if (reading.Records.Any(x => x.Name == found.FileName.Name))
        {
            return Refused($"{found.FileName.Name.Value} is already recorded.");
        }

        if (ProblemOfRecording(found, reading.Records) is { } problem)
        {
            return Refused(
                $"{found.FileName.Label} cannot come next in this history: {problem}. {Remedy(found, reading.Records)}"
            );
        }

        await RecordAsync(held.Session, history, [found], RecordedBy.Marked, cancellationToken)
            .ConfigureAwait(false);

        return new RecordingReport([found.FileName.Label], null)
        {
            Notes = ["Nothing ran, and nothing of the database was verified."],
        };
    }

    /// <summary>Removes the record of one migration, whether or not it has its file.</summary>
    /// <param name="migration">Its number, name or label; the name alone when no file has it.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async ValueTask<RecordingReport> ForgetAsync(
        string migration,
        CancellationToken cancellationToken = default
    )
    {
        var name = FileOf(migration)?.FileName.Name.Value ?? migration;

        await using var held = await _database
            .LockAsync(dataSource, cancellationToken)
            .ConfigureAwait(false);

        var history = _database.HistoryOf(held.Session, _historySchema);

        var reading = await history
            .ReadAsync(held.Session, cancellationToken)
            .ConfigureAwait(false);

        if (reading.Refusal is not null)
        {
            return new RecordingReport([], reading.Refusal);
        }

        var isForgotten =
            reading.IsThere
            && await history
                .ForgetAsync(held.Session, name, cancellationToken)
                .ConfigureAwait(false);

        return isForgotten
            ? new RecordingReport([name], null)
            {
                Notes = ["Nothing of the database was changed but its history."],
            }
            : Refused($"{name} is not recorded.");
    }

    // An order that 'apply' would refuse is not recorded. A history with a name that no file has is for 'apply' to refuse.
    private string? ProblemOfRecording(
        ReadMigration migration,
        IReadOnlyList<HistoryRecord> records
    )
    {
        var known = _directory.Files.Select(x => x.FileName.Name).ToHashSet();

        return records.All(x => known.Contains(x.Name))
            ? DatabaseOrder.ProblemAfter(
                prepared,
                records.Select(x => x.Name).Append(migration.FileName.Name)
            )
            : null;
    }

    // What to do about the migrations before it that are not recorded, and about those that are.
    private string Remedy(ReadMigration migration, IReadOnlyList<HistoryRecord> records)
    {
        const string forget =
            "If one that is recorded needs it, forget that one, and mark it again after it.";

        var scripts = ScriptsOfMissing(migration, records);

        return scripts.Count == 0
            ? forget
            : "If this database already has what the migrations it needs do, mark those first; if not, run the SQL "
                + $"that {string.Join(" and ", scripts)} gives, with the other tool. {forget}";
    }

    // A script for each run of migrations before this one that the history lacks: a block of one that is recorded
    // would stop the script.
    private List<string> ScriptsOfMissing(
        ReadMigration migration,
        IReadOnlyList<HistoryRecord> records
    )
    {
        var recorded = records.Select(x => x.Name).ToHashSet();
        var earlier = _directory.Files.Where(x => x.FileName.Number < migration.FileName.Number);
        var runs = new List<List<ReadMigration>>();
        var isRunOpen = false;

        foreach (var file in earlier)
        {
            if (recorded.Contains(file.FileName.Name))
            {
                isRunOpen = false;

                continue;
            }

            if (!isRunOpen)
            {
                runs.Add([]);
                isRunOpen = true;
            }

            runs[^1].Add(file);
        }

        return [.. runs.Select(ScriptOf)];
    }

    private string ScriptOf(IReadOnlyList<ReadMigration> run)
    {
        var names = run.Select(x => x.FileName.Name).ToHashSet();

        var drops = prepared
            .Sequence.Migrations.Where(x => names.Contains(x.File.Name))
            .Any(x => x.Drops.Count > 0);

        return $"'{_script.For(run[0].FileName.Number, run[^1].FileName.Number, drops)}'";
    }

    // The program refuses to run over such a table, so the person is told what makes it right.
    private IEnumerable<string> PoliciesLacking(
        IReadOnlyList<LackingPolicy> lacking,
        IReadOnlyList<ReadMigration> recorded
    ) =>
        lacking.Count == 0
            ? []
            :
            [
                .. lacking.Select(x =>
                    $"{x.Table} is not held by the policy \"{x.Name}\" of the schema."
                ),
                "The program refuses to run over a table without its policy: run the statements of the policies that "
                    + $"{ScriptOf(recorded)} gives, after dropping one of that name if it is there.",
            ];

    // What 'apply' refuses for what the files say is not recorded either.
    private MigrationRefusal? BarredFrom(IReadOnlyList<ReadMigration> recorded)
    {
        var names = recorded.Select(x => x.FileName.Name).ToHashSet();

        var migrations = prepared.Sequence.Migrations.Where(x => names.Contains(x.File.Name));

        return prepared.Undecided ?? _historySchema.RefusalOf(migrations);
    }

    // What a baseline leaves to 'apply'.
    private List<PreparedMigration> LackedBeyond(IReadOnlyList<ReadMigration> recorded)
    {
        var names = recorded.Select(x => x.FileName.Name).ToHashSet();

        return [.. prepared.Sequence.Migrations.Where(x => !names.Contains(x.File.Name))];
    }

    private ReadMigration? FileOf(string migration) =>
        _directory.Files.FirstOrDefault(x =>
            x.FileName.Name.Value == migration
            || x.FileName.Label == migration
            || (
                int.TryParse(
                    migration,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var number
                )
                && x.FileName.Number == number
            )
        );

    // The tables of the schema that the migrations up to the last of them give.
    private async ValueTask<TableFindings> LookForAsync(
        IDbSession session,
        IReadOnlyList<ReadMigration> recorded,
        CancellationToken cancellationToken
    )
    {
        var state = _directory.Replay(recorded).Final;
        var catalog = _database.TablesOf(session);
        var live = state.Identities.Select(x => x.Id).ToHashSet();

        var kept = state
            .Columns.SelectMany(x => x.Parts, (column, part) => (Column: column, part.Column))
            .ToLookup(x => $"{x.Column.Module}.{x.Column.Entity}", x => x.Item2);

        var missing = new List<string>();
        var notes = new List<string>();
        var lacking = new List<LackingPolicy>();

        foreach (var table in PhysicalLowering.TablesOf(state, [], _directory.Convention))
        {
            var findings = await catalog
                .LookForAsync(
                    table,
                    live.Contains(table.Id),
                    kept[table.Declared.Entity!].ToHashSet(),
                    cancellationToken
                )
                .ConfigureAwait(false);

            missing.AddRange(findings.Missing);
            notes.AddRange(findings.Notes);
            lacking.AddRange(findings.Lacking);
        }

        return new TableFindings(missing, notes) { Lacking = lacking };
    }

    private async ValueTask RecordAsync(
        IDbSession session,
        IHistoryRecords history,
        IReadOnlyList<ReadMigration> migrations,
        RecordedBy how,
        CancellationToken cancellationToken
    )
    {
        var byName = prepared.Sequence.Migrations.ToDictionary(x => x.File.Name);

        await session.BeginAsync(cancellationToken).ConfigureAwait(false);
        await history.CreateIfMissingAsync(session, cancellationToken).ConfigureAwait(false);

        foreach (var migration in migrations)
        {
            await history
                .RecordAsync(
                    session,
                    byName[migration.FileName.Name],
                    how,
                    toolVersion,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }

        // A commit that has begun is not cancelled.
        await session.CommitAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private static RecordingReport Refused(string why) =>
        new([], MigrationRefusal.Of(DiagnosticDescriptors.BaselineRefused, why));
}
