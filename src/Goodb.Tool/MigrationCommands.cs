using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;
using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Migrations;
using Goodb.Provider.PostgreSql;

namespace Goodb.Tool;

/// <summary>
/// The `goodb migration` command handlers (Feature 014). Each is a thin wrapper over
/// <see cref="MigrationRunner"/>. The current schema snapshot comes from
/// <see cref="SchemaSnapshotRegistry.Current"/> (populated by the generator when the consumer's compiled
/// schema is loaded into this process); apply/status connect via <c>--connection</c> or <c>GOODB_DB</c>.
/// </summary>
internal static class MigrationCommands
{
    /// <summary>Create a migration capturing the change since the last migration.</summary>
    /// <param name="name">-n, A human-readable migration name.</param>
    /// <param name="migrationsDir">Directory holding migration artifacts.</param>
    public static int Create(string name = "migration", string migrationsDir = "migrations")
    {
        var snapshot = CurrentSnapshotOrNull();
        if (snapshot is null)
        {
            return NoSnapshot();
        }

        var result = MigrationRunner.Create(snapshot, migrationsDir, name);
        if (result.Refusal is not null)
        {
            Console.Error.WriteLine(result.Refusal);
            return 1;
        }

        foreach (var line in Report(result))
        {
            Console.WriteLine(line);
        }

        return 0;
    }

    /// <summary>What <c>create</c> prints for a chain it could add to.</summary>
    internal static IReadOnlyList<string> Report(CreateResult result)
    {
        var headline =
            result.Created ? $"Created {result.Path}"
            : result.Unsupported.Count > 0 ? "No migration written."
            : "No schema changes.";

        return
        [
            headline,
            .. result.Unsupported.Select(x =>
                $"  ! unsupported (handle manually): {x.Description}"
            ),
        ];
    }

    /// <summary>Apply pending migrations to the database.</summary>
    /// <param name="connection">-c, PostgreSQL connection string (else GOODB_DB).</param>
    /// <param name="allowDestructive">Allow applying migrations that drop data.</param>
    /// <param name="migrationsDir">Directory holding migration artifacts.</param>
    public static async Task<int> ApplyAsync(
        string? connection = null,
        bool allowDestructive = false,
        string migrationsDir = "migrations"
    )
    {
        var cs = Connection(connection);
        if (cs is null)
        {
            return NoConnection();
        }

        await using var ds = GoodbPostgres.CreateDataSource(cs);
        var result = await ApplyPrintingAsync(ds, migrationsDir, allowDestructive);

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

    /// <summary>Record the first migration as applied, without running it, for a database that has its tables.</summary>
    /// <param name="connection">-c, PostgreSQL connection string (else GOODB_DB).</param>
    /// <param name="migrationsDir">Directory holding migration artifacts.</param>
    public static async Task<int> BaselineAsync(
        string? connection = null,
        string migrationsDir = "migrations"
    )
    {
        var cs = Connection(connection);

        if (cs is null)
        {
            return NoConnection();
        }

        if (IsSqlite(cs))
        {
            await Console.Error.WriteLineAsync(
                "Baseline targets PostgreSQL, as apply does; this is a SQLite connection string."
            );

            return 1;
        }

        await using var ds = GoodbPostgres.CreateDataSource(cs);
        var result = await MigrationRunner.BaselineAsync(ds, migrationsDir);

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

    // What was applied stays applied, whatever a later migration is refused for or fails with.
    private static async Task<ApplyResult> ApplyPrintingAsync(
        IDataSource dataSource,
        string migrationsDir,
        bool allowDestructive
    )
    {
        var applied = new List<string>();

        try
        {
            return await MigrationRunner.ApplyAsync(
                dataSource,
                migrationsDir,
                allowDestructive,
                applied.Add
            );
        }
        finally
        {
            if (applied.Count > 0)
            {
                await Console.Out.WriteLineAsync("Applied: " + string.Join(", ", applied));
            }
        }
    }

    /// <summary>Report migration status (up-to-date / pending / drift / diverged).</summary>
    /// <param name="connection">-c, PostgreSQL connection string (else GOODB_DB).</param>
    /// <param name="migrationsDir">Directory holding migration artifacts.</param>
    public static async Task<int> StatusAsync(
        string? connection = null,
        string migrationsDir = "migrations"
    )
    {
        var cs = Connection(connection);
        if (cs is null)
        {
            return NoConnection();
        }

        // Without a loaded model we cannot tell drift from "no schema" — diffing against an empty model
        // would falsely report Drift (suggesting a migration that drops everything). Refuse clearly.
        var snapshot = CurrentSnapshotOrNull();
        if (snapshot is null)
        {
            return NoSnapshot();
        }

        await using var ds = GoodbPostgres.CreateDataSource(cs);
        var status = await MigrationRunner.StatusAsync(ds, migrationsDir, snapshot);
        await Console.Out.WriteLineAsync($"State: {status.State}");
        if (status.Pending.Count > 0)
        {
            await Console.Out.WriteLineAsync("  pending: " + string.Join(", ", status.Pending));
        }

        if (status.Detail is not null)
        {
            await Console.Out.WriteLineAsync("  " + status.Detail);
        }

        return status.State == MigrationState.Diverged ? 1 : 0;
    }

    /// <summary>Render a migration's operations to SQL for a provider, without touching a database.</summary>
    /// <param name="provider">Target provider: postgres or sqlite.</param>
    /// <param name="migration">Migration id (default: latest).</param>
    /// <param name="migrationsDir">Directory holding migration artifacts.</param>
    public static int DryRun(
        string provider = "postgres",
        string? migration = null,
        string migrationsDir = "migrations"
    )
    {
        var chain = MigrationChain.Load(migrationsDir);
        var target = migration is null
            ? chain.Head
            : System.Linq.Enumerable.FirstOrDefault(chain.Migrations, m => m.Id == migration);
        if (target is null)
        {
            Console.Error.WriteLine("No migration found.");
            return 1;
        }

        DialectId dialect;
        switch (provider.ToLowerInvariant())
        {
            case "postgres":
            case "postgresql":
                dialect = DialectId.PostgreSql;
                break;
            case "sqlite":
                dialect = DialectId.Sqlite;
                break;
            default:
                Console.Error.WriteLine(
                    $"Unknown provider '{provider}'. Use 'postgres' or 'sqlite'."
                );
                return 1;
        }

        Console.Write(MigrationRunner.DryRun(target, dialect));
        return 0;
    }

    private static SchemaSnapshot? CurrentSnapshotOrNull() => SchemaSnapshotRegistry.Current;

    private static string? Connection(string? connection) =>
        connection ?? Environment.GetEnvironmentVariable("GOODB_DB");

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

    private static int NoSnapshot()
    {
        Console.Error.WriteLine(
            "No compiled schema snapshot is loaded. Run the tool in a context where the project's "
                + "generated Goodb schema is available (the snapshot is registered at module init)."
        );
        return 1;
    }

    private static int NoConnection()
    {
        Console.Error.WriteLine("No database connection. Pass --connection or set GOODB_DB.");
        return 1;
    }
}
