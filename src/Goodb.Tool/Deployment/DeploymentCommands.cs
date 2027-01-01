using System;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Files;
using Goodb.Migrations.Status;
using Goodb.Tool.CommandLine;
using Goodb.Tool.CompiledSchema;
using Goodb.Tool.Databases;
using Goodb.Tool.Folders;
using Goodb.Tool.Presentation;
using Goodb.Tool.Projects;

namespace Goodb.Tool.Deployment;

/// <summary>The commands that bring a database up to the migrations: <c>apply</c> and <c>script</c>.</summary>
internal static class DeploymentCommands
{
    /// <summary>
    /// Apply pending migrations to the database. Works from the migration files alone; with --project it then says
    /// which declared functions the database does not have, or has as VOLATILE where they are '@pure'.
    /// </summary>
    /// <param name="connection">-c, PostgreSQL or SQLite connection string (else GOODB_DB).</param>
    /// <param name="allowDestructive">Allow applying migrations that drop data.</param>
    /// <param name="migrationsDir">Folder of the migrations, relative to the current folder (default: migrations).</param>
    /// <param name="historySchema">Database schema of the history (default: goodb).</param>
    /// <param name="project">A .csproj or its folder, to look for the functions that it declares (default: none).</param>
    /// <param name="noBuild">Read the assembly that is there instead of building the project.</param>
    /// <param name="configuration">Build configuration of the project.</param>
    /// <param name="framework">Target framework, for a project that has several.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<int> ApplyAsync(
        string? connection = null,
        bool allowDestructive = false,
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
        await using var target = DatabaseTarget.Required(connection);
        var folder = MigrationsFolder.At(migrationsDir).RequireExisting();
        var request = new ProjectRequest(project, noBuild, configuration, framework);

        var (directory, _) = await DatabaseAdmission.ReadAsync(
            target.Database,
            folder,
            request,
            cancellationToken
        );

        var applier = new MigrationApplier(
            target.DataSource,
            ToolRelease.Version,
            HistoryLocation.Of(historySchema),
            migrationsDir
        );

        var report = await applier.ApplyAsync(
            PreparedDirectory.Of(directory, target.Database),
            allowDestructive,
            onApplied: (migration, rows) =>
            {
                Console.WriteLine($"Applied: {migration}");

                foreach (var written in rows)
                {
                    Console.WriteLine($"  {written.Source}: {written.Count} row(s)");
                }
            },
            onWarning: x => ProblemPresenter.Warn([x]),
            cancellationToken
        );

        ProblemPresenter.Warn(report.Notes);

        if (report.Refusal is { } refusal)
        {
            ProblemPresenter.Show(refusal);

            return 1;
        }

        if (report.Applied.Count == 0)
        {
            Console.WriteLine("Already up to date.");
        }

        if (request.IsGiven)
        {
            await WarnOfFunctionsAsync(target, directory, request, cancellationToken);
        }

        return 0;
    }

    // 043, 111: what the project declares of functions and the database lacks or has otherwise. It is a warning, and so is
    // every reason for which it cannot be said.
    private static async Task WarnOfFunctionsAsync(
        DatabaseTarget target,
        ReadableDirectory directory,
        ProjectRequest request,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var built = await ProjectBuild.OfAsync(request, Console.Error, cancellationToken);
            var sources = ProjectSchema.Read(built);

            var reader = new MigrationStatusReader(directory, target.Database)
            {
                Target = built.Database,
            };

            var missing = await reader.MissingFunctionsAsync(
                target.DataSource,
                sources,
                cancellationToken
            );

            ProblemPresenter.Warn(
                missing?.Select(x => "the database does not have the function " + x)
                    ??
                    [
                        "the declared functions were not looked for: the schema files of the project cannot be read "
                            + "together. 'goodb migration status' says why.",
                    ]
            );

            ProblemPresenter.Warn(
                await reader.NotPureFunctionsAsync(target.DataSource, sources, cancellationToken)
            );
        }
        catch (Exception exception)
            when (exception
                    is CommandFailedException
                        or DbException
                        or IOException
                        or UnauthorizedAccessException
            )
        {
            ProblemPresenter.Warn([
                $"the declared functions were not looked for: {exception.Message}",
            ]);
        }
    }

    /// <summary>Write the SQL of migrations for one database, to be run by another tool. Needs no database.</summary>
    /// <param name="provider">The database: postgres or sqlite.</param>
    /// <param name="from">Number of the first migration (default: the first).</param>
    /// <param name="to">Number of the last migration (default: the last).</param>
    /// <param name="allowDestructive">Allow migrations that drop data.</param>
    /// <param name="migrationsDir">Folder of the migrations, relative to the current folder (default: migrations).</param>
    /// <param name="historySchema">Database schema of the history (default: goodb).</param>
    /// <param name="project">A .csproj or its folder, which says its databases (default: the one project of the current folder, if any).</param>
    /// <param name="noBuild">Accepted as by the commands that build: this one never builds the project.</param>
    /// <param name="configuration">Build configuration of the project.</param>
    /// <param name="framework">Target framework, for a project that has several.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<int> ScriptAsync(
        string? provider = null,
        int? from = null,
        int? to = null,
        bool allowDestructive = false,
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
        var database = DatabaseOf(provider);
        var folder = MigrationsFolder.At(migrationsDir).RequireExisting();

        var (directory, _) = await DatabaseAdmission.ReadAsync(
            database,
            folder,
            new ProjectRequest(project, noBuild, configuration, framework),
            cancellationToken
        );

        var sequence = PreparedDirectory.Of(directory, database).Sequence;
        var (first, last) = (from ?? 1, to ?? int.MaxValue);

        var chosen = sequence
            .Migrations.Where(x => x.File.Number >= first && x.File.Number <= last)
            .ToList();

        if (chosen.Count == 0)
        {
            throw new CommandFailedException(
                sequence.Migrations.Count == 0
                    ? "There is no migration."
                    : $"There is no migration in that range: they are 1 to {sequence.Migrations.Count}."
            );
        }

        var report = MigrationScript.Write(
            sequence,
            ToolRelease.Version,
            first,
            last,
            allowDestructive,
            HistoryLocation.Of(historySchema),
            migrationsDir
        );

        if (report.Refusal is { } refusal)
        {
            ProblemPresenter.Show(refusal);

            return 1;
        }

        ProblemPresenter.Warn(chosen.SelectMany(x => x.ScriptNotes));

        ProblemPresenter.Warn(
            chosen
                .SelectMany(x => x.Unmade)
                .Select(x => $"{x.Reason}: the script has its statements in comments")
        );

        Console.Write(report.Script);

        return 0;
    }

    private static IMigrationDatabase DatabaseOf(string? provider)
    {
        if (provider is null)
        {
            throw new CommandFailedException("Name the database with --provider.");
        }

        var given = provider.ToLowerInvariant();
        var name = given == "postgresql" ? PostgreSqlMigrationDatabase.Instance.Name : given;

        var databases = new IMigrationDatabase[]
        {
            PostgreSqlMigrationDatabase.Instance,
            SqliteMigrationDatabase.Instance,
        };

        return databases.FirstOrDefault(x => x.Name == name)
            ?? throw new CommandFailedException(
                $"Unknown provider '{provider}'. Use "
                    + string.Join(" or ", databases.Select(x => $"'{x.Name}'"))
                    + "."
            );
    }
}
