using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Migrations;
using Goodb.Provider.PostgreSql;
using Goodb.Tool.CommandLine;
using Goodb.Tool.CompiledSchema;
using Goodb.Tool.Projects;

namespace Goodb.Tool;

/// <summary>
/// The `goodb migration` command handlers (Feature 014). Each is a thin wrapper over
/// <see cref="MigrationRunner"/>. `create` and `status` read the schema of a compiled project; the others work from the
/// migration files alone. apply/baseline/status connect via <c>--connection</c> or <c>GOODB_DB</c>.
/// </summary>
internal static class MigrationCommands
{
    private const string DefaultMigrationsDir = "migrations";

    /// <summary>Create a migration with what changed in the schema of the project since the last one.</summary>
    /// <param name="name">-n, A human-readable migration name.</param>
    /// <param name="migrationsDir">Folder of the migrations, relative to the current folder (default: migrations).</param>
    /// <param name="project">A .csproj or its folder (default: the one project of the current folder).</param>
    /// <param name="noBuild">Read the assembly that is there instead of building the project.</param>
    /// <param name="configuration">Build configuration of the project.</param>
    /// <param name="framework">Target framework, for a project that has several.</param>
    public static async Task<int> CreateAsync(
        string name = "migration",
        string? migrationsDir = null,
        string? project = null,
        bool noBuild = false,
        string? configuration = null,
        string? framework = null
    )
    {
        var request = new ProjectRequest(project, noBuild, configuration, framework);
        var snapshot = await SchemaAsync(request);
        var result = MigrationRunner.Create(snapshot, migrationsDir ?? DefaultMigrationsDir, name);

        if (result.Refusal is not null)
        {
            throw new CommandFailedException(result.Refusal);
        }

        var unsupported = result
            .Unsupported.Select(x => $"  ! unsupported (handle manually): {x.Description}")
            .ToList();

        if (!result.Created)
        {
            if (unsupported.Count > 0)
            {
                throw new CommandFailedException(
                    "No migration was created: the schema changed in ways that cannot be generated.\n"
                        + string.Join('\n', unsupported)
                );
            }

            await Console.Out.WriteLineAsync("No schema changes.");

            return 0;
        }

        await Console.Out.WriteLineAsync($"Created {Path.GetFullPath(result.Path!)}");

        foreach (var line in unsupported)
        {
            await Console.Out.WriteLineAsync(line);
        }

        return 0;
    }

    /// <summary>Apply pending migrations to the database. Works from the migration files alone: no project.</summary>
    /// <param name="connection">-c, PostgreSQL connection string (else GOODB_DB).</param>
    /// <param name="allowDestructive">Allow applying migrations that drop data.</param>
    /// <param name="migrationsDir">Folder of the migrations, relative to the current folder (default: migrations).</param>
    public static async Task<int> ApplyAsync(
        string? connection = null,
        bool allowDestructive = false,
        string? migrationsDir = null
    )
    {
        var cs = Connection(connection);
        var migrations = ExistingMigrations(migrationsDir);

        await using var ds = GoodbPostgres.CreateDataSource(cs);
        var result = await ApplyAndTellAsync(ds, migrations, allowDestructive);

        if (result.Refusal is not null)
        {
            await Console.Error.WriteLineAsync(result.Refusal);
            return 1;
        }

        if (result.Applied.Count == 0)
        {
            await Console.Out.WriteLineAsync("Already up to date.");
        }

        return 0;
    }

    /// <summary>Record the first migration as applied, without running it, for a database that has its tables. Works from the migration files alone: no project.</summary>
    /// <param name="connection">-c, PostgreSQL connection string (else GOODB_DB).</param>
    /// <param name="migrationsDir">Folder of the migrations, relative to the current folder (default: migrations).</param>
    public static async Task<int> BaselineAsync(
        string? connection = null,
        string? migrationsDir = null
    )
    {
        var cs = Connection(connection);
        var migrations = ExistingMigrations(migrationsDir);

        if (IsSqlite(cs))
        {
            await Console.Error.WriteLineAsync(
                "Baseline targets PostgreSQL, as apply does; this is a SQLite connection string."
            );

            return 1;
        }

        await using var ds = GoodbPostgres.CreateDataSource(cs);
        var result = await MigrationRunner.BaselineAsync(ds, migrations);

        if (result.Refusal is not null)
        {
            await Console.Error.WriteLineAsync(result.Refusal);

            return 1;
        }

        await Console.Out.WriteLineAsync(
            $"Recorded {result.Recorded} as applied, without running it. "
                + "Tables and columns are there; the types of the columns were not compared."
        );

        foreach (var constraint in result.ConstraintsNotFound)
        {
            await Console.Out.WriteLineAsync($"  ! not found by name: {constraint}");
        }

        return 0;
    }

    /// <summary>Report migration status (up-to-date / pending / drift / diverged). Drift needs the schema of a project; without one the rest is reported.</summary>
    /// <param name="connection">-c, PostgreSQL connection string (else GOODB_DB).</param>
    /// <param name="migrationsDir">Folder of the migrations, relative to the current folder (default: migrations).</param>
    /// <param name="project">A .csproj or its folder (default: the one project of the current folder, if any).</param>
    /// <param name="noBuild">Read the assembly that is there instead of building the project.</param>
    /// <param name="configuration">Build configuration of the project.</param>
    /// <param name="framework">Target framework, for a project that has several.</param>
    public static async Task<int> StatusAsync(
        string? connection = null,
        string? migrationsDir = null,
        string? project = null,
        bool noBuild = false,
        string? configuration = null,
        string? framework = null
    )
    {
        var cs = Connection(connection);
        var request = new ProjectRequest(project, noBuild, configuration, framework);
        var readsSchema = request.IsGiven || ProjectFile.IsInCurrentFolder();

        // Without a schema the files are all there is to compare the database with.
        var migrations =
            readsSchema && migrationsDir is null
                ? DefaultMigrationsDir
                : ExistingMigrations(migrationsDir);

        // Before the first migration that is so; from the wrong folder it is a mistake that this says.
        if (!Directory.Exists(migrations))
        {
            await Console.Error.WriteLineAsync(
                $"There is no folder of migrations '{Path.GetFullPath(migrations)}': no migration was compared."
            );
        }

        var current = readsSchema ? await SchemaAsync(request) : LastRecordedSchema(migrations);

        await using var ds = GoodbPostgres.CreateDataSource(cs);
        var status = await MigrationRunner.StatusAsync(ds, migrations, current);
        await ReportAsync(status);

        if (!readsSchema)
        {
            await Console.Out.WriteLineAsync(
                "Drift: not checked, because there is no single project in the current folder. "
                    + "Name one with --project."
            );
        }

        return status.State == MigrationState.Diverged ? 1 : 0;
    }

    /// <summary>Render a migration's operations to SQL for a provider, without touching a database. Works from the migration files alone: no project.</summary>
    /// <param name="provider">Target provider: postgres or sqlite.</param>
    /// <param name="migration">Migration id (default: latest).</param>
    /// <param name="migrationsDir">Folder of the migrations, relative to the current folder (default: migrations).</param>
    public static int DryRun(
        string provider = "postgres",
        string? migration = null,
        string? migrationsDir = null
    )
    {
        var dialect = provider.ToLowerInvariant() switch
        {
            "postgres" or "postgresql" => DialectId.PostgreSql,
            "sqlite" => DialectId.Sqlite,
            _ => throw new CommandFailedException(
                $"Unknown provider '{provider}'. Use 'postgres' or 'sqlite'."
            ),
        };

        var chain = MigrationChain.Load(ExistingMigrations(migrationsDir));

        var target =
            (
                migration is null
                    ? chain.Head
                    : chain.Migrations.FirstOrDefault(m => m.Id == migration)
            ) ?? throw new CommandFailedException("No migration found.");

        Console.Write(MigrationRunner.DryRun(target, dialect));

        return 0;
    }

    // What was applied stays applied, whatever a later migration is refused for or fails with.
    private static async Task<ApplyResult> ApplyAndTellAsync(
        IDataSource dataSource,
        string migrationsDir,
        bool allowDestructive
    )
    {
        var applied = new List<string>();

        try
        {
            var result = await MigrationRunner.ApplyAsync(
                dataSource,
                migrationsDir,
                allowDestructive,
                applied.Add
            );

            await TellAppliedAsync(applied);

            return result;
        }
        catch (Exception exception)
        {
            await TellAppliedAsync(applied);

            // Before the error itself, which is told where the command ends.
            if (exception.Data[MigrationRunner.FailedMigrationKey] is string failed)
            {
                await Console.Error.WriteLineAsync($"Migration {failed} failed.");
            }

            throw;
        }
    }

    private static async Task TellAppliedAsync(List<string> applied)
    {
        if (applied.Count > 0)
        {
            await Console.Out.WriteLineAsync("Applied: " + string.Join(", ", applied));
        }
    }

    private static async Task<SchemaSnapshot> SchemaAsync(ProjectRequest request) =>
        ProjectSchema.Read(await ProjectBuild.OfAsync(request));

    // Comparing the last migration with itself finds no drift: diffing against an empty model would instead report every
    // table as dropped.
    private static SchemaSnapshot LastRecordedSchema(string migrations) =>
        MigrationChain.Load(migrations).Head?.PostSnapshot ?? SchemaSnapshotRegistry.Empty;

    private static async Task ReportAsync(StatusResult status)
    {
        await Console.Out.WriteLineAsync($"State: {status.State}");

        if (status.Pending.Count > 0)
        {
            await Console.Out.WriteLineAsync("  pending: " + string.Join(", ", status.Pending));
        }

        if (status.Detail is not null)
        {
            var writer = status.State == MigrationState.Diverged ? Console.Error : Console.Out;
            await writer.WriteLineAsync("  " + status.Detail);
        }
    }

    // A folder that is not there holds no migration, which would pass for a database that is up to date.
    private static string ExistingMigrations(string? migrationsDir)
    {
        var folder = migrationsDir ?? DefaultMigrationsDir;

        return Directory.Exists(folder)
            ? folder
            : throw new CommandFailedException(
                $"There is no folder of migrations '{Path.GetFullPath(folder)}'. "
                    + "Run from the folder that holds it, or name it with --migrations-dir."
            );
    }

    private static string Connection(string? connection) =>
        connection
        ?? Environment.GetEnvironmentVariable("GOODB_DB")
        ?? throw new CommandFailedException(
            "No database connection. Pass --connection or set GOODB_DB."
        );

    // SQLite names its database by one of these keys, anywhere in the string, and PostgreSQL has none of them.
    private static bool IsSqlite(string connection)
    {
        // A PostgreSQL URI has no keys to read.
        if (
            connection.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
            || connection.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase)
        )
        {
            return false;
        }

        var keys = new DbConnectionStringBuilder { ConnectionString = connection };

        return keys.ContainsKey("Data Source")
            || keys.ContainsKey("DataSource")
            || keys.ContainsKey("Filename");
    }
}
