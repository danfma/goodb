using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ConsoleAppFramework;
using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using Goodb.SourceGeneration.Emit;
using Goodb.Tool.CommandLine;
using Goodb.Tool.CompiledSchema;
using Goodb.Tool.Databases;
using Goodb.Tool.Folders;
using Goodb.Tool.Presentation;
using Goodb.Tool.Projects;

namespace Goodb.Tool.History;

/// <summary>
/// The commands about what a database records of the migrations: <c>status</c>, <c>baseline</c> and <c>mark</c>.
/// </summary>
internal static class HistoryCommands
{
    /// <summary>
    /// Say what is pending, what of the project has no migration, and what diverged. Without a connection it looks at
    /// the files alone; without a project it does not look for drift.
    /// </summary>
    /// <param name="connection">-c, PostgreSQL or SQLite connection string (else GOODB_DB).</param>
    /// <param name="check">End with 1 also when something is pending or drifts, for CI.</param>
    /// <param name="strict">End with 1 also when anything is warned about, or wrong with a migration, for CI.</param>
    /// <param name="migrationsDir">Folder of the migrations, relative to the current folder (default: migrations).</param>
    /// <param name="historySchema">Database schema of the history (default: goodb).</param>
    /// <param name="project">A .csproj or its folder (default: the one project of the current folder, if any).</param>
    /// <param name="noBuild">Read the assembly that is there instead of building the project.</param>
    /// <param name="configuration">Build configuration of the project.</param>
    /// <param name="framework">Target framework, for a project that has several.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<int> StatusAsync(
        string? connection = null,
        bool check = false,
        bool strict = false,
        string? migrationsDir = null,
        string? historySchema = null,
        string? project = null,
        bool noBuild = false,
        string? configuration = null,
        string? framework = null,
        CancellationToken cancellationToken = default
    )
    {
        ProblemPresenter.CommandsCarry(new GivenOptions(historySchema, migrationsDir));
        var request = new ProjectRequest(project, noBuild, configuration, framework);
        var readsSchema = request.IsGiven || ProjectFile.IsInCurrentFolder();
        var folder = MigrationsFolder.At(migrationsDir);

        // Without a schema the files are all there is. With one, before the first migration there is no folder yet; from
        // the wrong folder that is a mistake, which this says.
        if (!readsSchema)
        {
            folder.RequireExisting();
        }
        else if (!folder.Exists)
        {
            await Console.Error.WriteLineAsync(ProblemPresenter.Said(folder.Missing));
        }

        var built = readsSchema
            ? await ProjectBuild.OfAsync(request, Console.Out, cancellationToken)
            : null;

        var sources = built is null ? null : ProjectSchema.Read(built);

        var reading = await ReadStatusAsync(
            folder,
            migrationsDir,
            connection,
            historySchema,
            sources,
            built?.Database,
            cancellationToken
        );

        var status = reading.Status;

        Tell(status, readsSchema);

        var isRefused = strict && reading.HasProblems;

        if (isRefused)
        {
            await Console.Error.WriteLineAsync(
                "Failed because --strict allows no warning and no error."
            );
        }

        var isBehind =
            status.MissingFunctions.Count > 0
            || status.Standing.HasFlag(Standing.Pending)
            || status.Standing.HasFlag(Standing.Drift)
            || !status.IsDriftLookedAt;

        return status.Standing.HasFlag(Standing.Diverged) || (check && isBehind) || isRefused
            ? 1
            : 0;
    }

    /// <summary>
    /// Record migrations as applied, without running them, for a database that has their tables.
    /// </summary>
    /// <param name="through">Number of the last of them (default: the first migration).</param>
    /// <param name="connection">-c, PostgreSQL or SQLite connection string (else GOODB_DB).</param>
    /// <param name="migrationsDir">Folder of the migrations, relative to the current folder (default: migrations).</param>
    /// <param name="historySchema">Database schema of the history (default: goodb).</param>
    /// <param name="project">A .csproj or its folder, which says its databases (default: the one project of the current folder, if any).</param>
    /// <param name="noBuild">Accepted as by the commands that build: this one never builds the project.</param>
    /// <param name="configuration">Build configuration of the project.</param>
    /// <param name="framework">Target framework, for a project that has several.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<int> BaselineAsync(
        int? through = null,
        string? connection = null,
        string? migrationsDir = null,
        string? historySchema = null,
        string? project = null,
        bool noBuild = false,
        string? configuration = null,
        string? framework = null,
        CancellationToken cancellationToken = default
    )
    {
        ProblemPresenter.CommandsCarry(new GivenOptions(historySchema, migrationsDir));
        await using var target = DatabaseTarget.Existing(connection);

        var recorder = await RecorderOfAsync(
            target,
            migrationsDir,
            historySchema,
            new ProjectRequest(project, noBuild, configuration, framework),
            cancellationToken
        );

        var report = await recorder.BaselineAsync(through, cancellationToken);

        return Tell(report, "Recorded as applied, without running it");
    }

    /// <summary>
    /// Record one migration as applied, or forget its record, or record converted files again, without running anything.
    /// </summary>
    /// <param name="migration">The number or name of the migration; none with --converted.</param>
    /// <param name="applied">Record it as applied.</param>
    /// <param name="forget">Remove its record.</param>
    /// <param name="converted">Write the new hash of every applied file that was converted and runs what it ran.</param>
    /// <param name="accept">With --converted, those recorded without SQL, or with other SQL now, that are taken as they are, as a,b.</param>
    /// <param name="connection">-c, PostgreSQL or SQLite connection string (else GOODB_DB).</param>
    /// <param name="migrationsDir">Folder of the migrations, relative to the current folder (default: migrations).</param>
    /// <param name="historySchema">Database schema of the history (default: goodb).</param>
    /// <param name="project">A .csproj or its folder, which says its databases (default: the one project of the current folder, if any).</param>
    /// <param name="noBuild">Accepted as by the commands that build: this one never builds the project.</param>
    /// <param name="configuration">Build configuration of the project.</param>
    /// <param name="framework">Target framework, for a project that has several.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<int> MarkAsync(
        [Argument] string migration = "",
        bool applied = false,
        bool forget = false,
        bool converted = false,
        string[]? accept = null,
        string? connection = null,
        string? migrationsDir = null,
        string? historySchema = null,
        string? project = null,
        bool noBuild = false,
        string? configuration = null,
        string? framework = null,
        CancellationToken cancellationToken = default
    )
    {
        ProblemPresenter.CommandsCarry(new GivenOptions(historySchema, migrationsDir));

        // The parser takes what stands first for the argument, an option too.
        if (migration.StartsWith('-'))
        {
            throw new CommandFailedException(
                "Name the migration before the options: 'goodb migration mark <number or name> --applied'."
            );
        }

        if (new[] { applied, forget, converted }.Count(x => x) != 1)
        {
            throw new CommandFailedException("Give one of --applied and --forget, or --converted.");
        }

        if (converted != (migration.Length == 0))
        {
            throw new CommandFailedException(
                converted
                    ? "--converted takes no migration: it looks at every applied one."
                    : "Name the migration: 'goodb migration mark <number or name> --applied'."
            );
        }

        if (!converted && accept is not null)
        {
            throw new CommandFailedException("--accept goes with --converted.");
        }

        var request = new ProjectRequest(project, noBuild, configuration, framework);
        await using var target = DatabaseTarget.Existing(connection);

        if (converted)
        {
            var ofConverted = new ConvertedMigrationRecorder(
                await PreparedForAsync(target, migrationsDir, request, cancellationToken),
                target.DataSource,
                HistoryLocation.Of(historySchema),
                target.Database == SqliteMigrationDatabase.Instance ? EmptyDatabases.Sqlite : null
            );

            return Tell(
                await ofConverted.MarkConvertedAsync(accept ?? [], cancellationToken),
                "Recorded with the new hash"
            );
        }

        var recorder = await RecorderOfAsync(
            target,
            migrationsDir,
            historySchema,
            request,
            cancellationToken
        );

        return applied
            ? Tell(
                await recorder.MarkAppliedAsync(migration, cancellationToken),
                "Recorded as applied"
            )
            : Tell(await recorder.ForgetAsync(migration, cancellationToken), "Forgot");
    }

    private static async Task<MigrationRecorder> RecorderOfAsync(
        DatabaseTarget target,
        string? migrationsDir,
        string? historySchema,
        ProjectRequest request,
        CancellationToken cancellationToken
    ) =>
        new(
            await PreparedForAsync(target, migrationsDir, request, cancellationToken),
            target.DataSource,
            ToolRelease.Version,
            HistoryLocation.Of(historySchema),
            migrationsDir
        );

    private static async Task<PreparedDirectory> PreparedForAsync(
        DatabaseTarget target,
        string? migrationsDir,
        ProjectRequest request,
        CancellationToken cancellationToken
    )
    {
        var folder = MigrationsFolder.At(migrationsDir).RequireExisting();

        var (directory, _) = await DatabaseAdmission.ReadAsync(
            target.Database,
            folder,
            request,
            cancellationToken
        );

        return PreparedDirectory.Of(directory, target.Database);
    }

    private static async Task<StatusReading> ReadStatusAsync(
        MigrationsFolder folder,
        string? migrationsDir,
        string? connection,
        string? historySchema,
        IReadOnlyList<SchemaSource>? sources,
        TargetDatabase? said,
        CancellationToken cancellationToken
    )
    {
        var replayTarget = said is TargetDatabase.PostgreSql or TargetDatabase.Sqlite ? said : null;

        var given = DatabaseTarget.ConnectionOf(connection);
        var isForSqlite =
            said is null && given is { Length: > 0 } && DatabaseTarget.IsSqlite(given);
        var read = folder.ReadWithProblems(replayTarget, isForSqlite);
        var schema = HistoryLocation.Of(historySchema);

        // What is said of the files alone is the same for every database.
        if (given is not { Length: > 0 })
        {
            var ofFiles = await new MigrationStatusReader(
                read.Directory,
                PostgreSqlMigrationDatabase.Instance,
                schema
            )
            {
                Target = said ?? TargetDatabase.Every,
            }.ReadAsync(dataSource: null, sources, cancellationToken);

            return StatusReading.From(ofFiles, read.HasProblems);
        }

        var (opened, missing) = DatabaseTarget.ForReading(given);
        await using var target = opened;

        DatabaseAdmission.Require(target.Database, read.Directory, said);

        if (missing is not null)
        {
            ProblemPresenter.Warn([$"There is no database '{missing}': nothing is applied to it."]);
        }

        var status = await new MigrationStatusReader(
            read.Directory,
            target.Database,
            schema,
            migrationsDir
        )
        {
            Target = said ?? TargetDatabase.Every,
        }.ReadAsync(target.DataSource, sources, cancellationToken);

        return StatusReading.From(status, read.HasProblems || missing is not null);
    }

    private static void Tell(MigrationStatus status, bool readsSchema)
    {
        Console.WriteLine($"State: {status.Standing}");

        if (status.Pending.Count > 0)
        {
            Console.WriteLine("  pending: " + string.Join(", ", status.Pending));
        }

        foreach (var divergence in status.Divergences)
        {
            ProblemPresenter.Show(divergence);
        }

        ProblemPresenter.Warn(status.Warnings);

        if (status.Drift.Count > 0)
        {
            Console.WriteLine(
                ProblemPresenter.Said("Drift: 'goodb migration create' would write:")
            );

            TellLines(status.Drift);
        }

        ProblemPresenter.Show(status.ProjectProblems);

        if (status.MissingFunctions.Count > 0)
        {
            Console.WriteLine("Missing functions (declared, not in the database):");
            TellLines(status.MissingFunctions);
        }

        if (!readsSchema)
        {
            Console.WriteLine(
                "Drift: not checked, because there is no single project in the current folder. "
                    + "Name one with --project."
            );
        }
        else if (!status.IsDriftLookedAt)
        {
            Console.WriteLine("Drift: not checked, because 'create' would refuse the project.");
        }

        if (!status.IsDatabaseLookedAt)
        {
            Console.WriteLine(
                "Pending and diverged: not looked at, without a connection (--connection or GOODB_DB)."
            );
        }

        if (status.Kept.Count > 0)
        {
            Console.WriteLine("Kept (in the database, not in the schema):");
            TellLines(status.Kept);
        }
    }

    private static int Tell(RecordingReport report, string done)
    {
        if (report.Refusal is { } refusal)
        {
            ProblemPresenter.Show(refusal);

            return 1;
        }

        if (report.Migrations.Count > 0)
        {
            Console.WriteLine($"{done}: {string.Join(", ", report.Migrations)}");
        }

        TellLines(report.Notes.Select(x => ProblemPresenter.Said(x, report.Cited)));

        return 0;
    }

    private static void TellLines(IEnumerable<string> lines)
    {
        foreach (var line in lines.Select(x => "  " + x))
        {
            Console.WriteLine(line);
        }
    }

    // An error of a migration, as a 'todo' that is left, is said and does not end 'status' with 1 by itself.
    private sealed record StatusReading(MigrationStatus Status, bool HasProblems)
    {
        public static StatusReading From(MigrationStatus status, bool hasReadProblems) =>
            new(
                status,
                hasReadProblems || status.Warnings.Count > 0 || status.ProjectProblems.Count > 0
            );
    }
}
