using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Tool.CommandLine;
using Goodb.Tool.Databases;
using Goodb.Tool.Folders;
using Goodb.Tool.Presentation;

namespace Goodb.Tool.Deployment;

/// <summary>The commands that bring a database up to the migrations: <c>apply</c> and <c>script</c>.</summary>
internal static class DeploymentCommands
{
    /// <summary>Apply pending migrations to the database. Works from the migration files alone: no project.</summary>
    /// <param name="connection">-c, PostgreSQL or SQLite connection string (else GOODB_DB).</param>
    /// <param name="allowDestructive">Allow applying migrations that drop data.</param>
    /// <param name="migrationsDir">Folder of the migrations, relative to the current folder (default: migrations).</param>
    /// <param name="historySchema">Database schema of the history (default: goodb).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<int> ApplyAsync(
        string? connection = null,
        bool allowDestructive = false,
        string? migrationsDir = null,
        string? historySchema = null,
        CancellationToken cancellationToken = default
    )
    {
        await using var target = DatabaseTarget.Required(connection);
        var directory = MigrationsFolder.At(migrationsDir).RequireExisting().Read();

        var applier = new MigrationApplier(
            target.Database,
            target.DataSource,
            ToolRelease.Version,
            HistoryLocation.Of(historySchema)
        );

        var report = await applier.ApplyAsync(
            PreparedDirectory.Of(directory, target.Database),
            allowDestructive,
            x => Console.WriteLine($"Applied: {x}"),
            cancellationToken
        );

        ProblemPresenter.Warn(report.Warnings);

        if (report.Refusal is { } refusal)
        {
            ProblemPresenter.Show(refusal);

            return 1;
        }

        if (report.Applied.Count == 0)
        {
            Console.WriteLine("Already up to date.");
        }

        return 0;
    }

    /// <summary>Write the SQL of migrations for one database, to be run by another tool. Needs no database.</summary>
    /// <param name="provider">The database: postgres or sqlite.</param>
    /// <param name="from">Number of the first migration (default: the first).</param>
    /// <param name="to">Number of the last migration (default: the last).</param>
    /// <param name="allowDestructive">Allow migrations that drop data.</param>
    /// <param name="migrationsDir">Folder of the migrations, relative to the current folder (default: migrations).</param>
    /// <param name="historySchema">Database schema of the history (default: goodb).</param>
    public static int Script(
        string? provider = null,
        int? from = null,
        int? to = null,
        bool allowDestructive = false,
        string? migrationsDir = null,
        string? historySchema = null
    )
    {
        var database = DatabaseOf(provider);
        var directory = MigrationsFolder.At(migrationsDir).RequireExisting().Read();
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
            database,
            sequence,
            ToolRelease.Version,
            first,
            last,
            allowDestructive,
            HistoryLocation.Of(historySchema)
        );

        if (report.Refusal is { } refusal)
        {
            ProblemPresenter.Show(refusal);

            return 1;
        }

        ProblemPresenter.Warn(chosen.SelectMany(x => x.Notes));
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
