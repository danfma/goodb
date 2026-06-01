using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Dormant.Abstractions.Migrations;
using Dormant.Abstractions.Providers;
using Dormant.Migrations.History;
using Dormant.Migrations.MigrationDdl;

namespace Dormant.Migrations;

/// <summary>The outcome category of a status check (Feature 014).</summary>
public enum MigrationState
{
    /// <summary>Database == chain and no uncaptured schema change.</summary>
    UpToDate,

    /// <summary>Migrations exist that are not applied to the database.</summary>
    Pending,

    /// <summary>The schema changed since the last migration (run create).</summary>
    Drift,

    /// <summary>The local chain and the database history (or the chain itself) are inconsistent.</summary>
    Diverged,
}

/// <summary>Result of <see cref="MigrationRunner.Create"/>.</summary>
public sealed record CreateResult(
    bool Created,
    string? Path,
    Migration? Migration,
    IReadOnlyList<UnsupportedChange> Unsupported,
    string? Refusal
);

/// <summary>Result of <see cref="MigrationRunner.ApplyAsync"/>.</summary>
public sealed record ApplyResult(
    IReadOnlyList<string> Applied,
    bool BlockedDestructive,
    string? Refusal
);

/// <summary>Result of <see cref="MigrationRunner.StatusAsync"/>.</summary>
public sealed record StatusResult(
    MigrationState State,
    IReadOnlyList<string> Pending,
    IReadOnlyList<string> Applied,
    string? Detail
);

/// <summary>
/// Orchestrates the migration workflow (Feature 014): create (diff → artifact), apply (render → execute
/// per dialect, transactional, history-recorded), status, and dry-run preview. Provider-agnostic — it
/// runs DDL through <see cref="IDataSource"/>/<see cref="IDbSession"/>; the CLI supplies a PostgreSQL one.
/// The current model's snapshot comes from the generator-emitted <see cref="SchemaSnapshotRegistry"/>.
/// </summary>
public static class MigrationRunner
{
    /// <summary>Captures the change between the recorded head snapshot and <paramref name="current"/>.</summary>
    public static CreateResult Create(SchemaSnapshot current, string migrationsDir, string name)
    {
        var chain = MigrationChain.Load(migrationsDir);
        var problems = chain.Validate();
        if (problems.Count > 0)
        {
            return new CreateResult(
                false,
                null,
                null,
                Array.Empty<UnsupportedChange>(),
                "Migration chain is inconsistent — rebase/repair required before creating a new migration:\n  "
                    + string.Join("\n  ", problems)
            );
        }

        var before = chain.Head?.PostSnapshot ?? SchemaSnapshotRegistry.Empty;
        var diff = SchemaDiffer.Diff(before, current);
        if (diff.IsEmpty)
        {
            return new CreateResult(false, null, null, diff.Unsupported, null);
        }

        var id = MigrationArtifactStore.NextId(chain.Migrations.Count);
        var migration = Migration.Create(id, name, chain.HeadHash, diff, current);
        var path = MigrationArtifactStore.Write(migrationsDir, migration);
        return new CreateResult(true, path, migration, diff.Unsupported, null);
    }

    /// <summary>Renders a migration's operations to SQL for a provider, without touching a database.</summary>
    public static string DryRun(Migration migration, DialectId dialect)
    {
        var renderer = MigrationDdlRenderers.For(dialect);
        var sb = new StringBuilder();
        foreach (var op in migration.Operations)
        {
            var sql = renderer.Render(op);
            sb.AppendLine(
                sql is null ? $"-- unsupported for {dialect}: {op.GetType().Name}" : sql + ";"
            );
        }

        return sb.ToString();
    }

    /// <summary>Applies pending migrations to the target database in order, transactionally.</summary>
    public static async ValueTask<ApplyResult> ApplyAsync(
        IDataSource dataSource,
        string migrationsDir,
        bool allowDestructive = false,
        CancellationToken ct = default
    )
    {
        var chain = MigrationChain.Load(migrationsDir);
        var problems = chain.Validate();
        if (problems.Count > 0)
        {
            return new ApplyResult(Array.Empty<string>(), false, string.Join("\n", problems));
        }

        IReadOnlyList<MigrationRecord> applied;
        await using (var db = await dataSource.OpenAsync(ct).ConfigureAwait(false))
        {
            // Apply is PostgreSQL-only in this prototype: the history INSERT uses PG positional
            // placeholders and SQLite's ALTER TABLE cannot express the full operation set. Fail clearly
            // rather than emitting SQL the target dialect will reject mid-apply.
            if (db.Dialect != DialectId.PostgreSql)
            {
                return new ApplyResult(
                    Array.Empty<string>(),
                    false,
                    $"Apply targets PostgreSQL in this prototype; the session dialect is {db.Dialect}."
                );
            }

            await db.BeginAsync(ct).ConfigureAwait(false);
            await MigrationHistory.EnsureTableAsync(db, ct).ConfigureAwait(false);
            applied = await MigrationHistory.GetAppliedAsync(db, ct).ConfigureAwait(false);
            await db.CommitAsync(ct).ConfigureAwait(false);
        }

        var divergence = DetectDivergence(chain, applied);
        if (divergence is not null)
        {
            return new ApplyResult(Array.Empty<string>(), false, divergence);
        }

        var appliedIds = new HashSet<string>(applied.Select(a => a.Id), StringComparer.Ordinal);
        var pending = chain.Migrations.Where(m => !appliedIds.Contains(m.Id)).ToList();

        var done = new List<string>();
        foreach (var migration in pending)
        {
            if (migration.IsDestructive && !allowDestructive)
            {
                return new ApplyResult(
                    done,
                    true,
                    $"Migration {migration.Id} '{migration.Name}' contains destructive operations. "
                        + "Re-run with --allow-destructive to apply it."
                );
            }

            await using var db = await dataSource.OpenAsync(ct).ConfigureAwait(false);
            var renderer = MigrationDdlRenderers.For(db.Dialect);
            await db.BeginAsync(ct).ConfigureAwait(false);
            try
            {
                foreach (var op in migration.Operations)
                {
                    var sql =
                        renderer.Render(op)
                        ?? throw new NotSupportedException(
                            $"Operation {op.GetType().Name} is not supported for dialect {db.Dialect}."
                        );
                    await db.ExecuteAsync(new Abstractions.Querying.PreparedStatement(sql), ct)
                        .ConfigureAwait(false);
                }

                await MigrationHistory.RecordAsync(db, migration, ct).ConfigureAwait(false);
                await db.CommitAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                await db.RollbackAsync(ct).ConfigureAwait(false);
                throw;
            }

            done.Add(migration.Id);
        }

        return new ApplyResult(done, false, null);
    }

    /// <summary>Reports applied / pending / drift / diverged.</summary>
    public static async ValueTask<StatusResult> StatusAsync(
        IDataSource dataSource,
        string migrationsDir,
        SchemaSnapshot current,
        CancellationToken ct = default
    )
    {
        var chain = MigrationChain.Load(migrationsDir);
        var problems = chain.Validate();
        if (problems.Count > 0)
        {
            return new StatusResult(
                MigrationState.Diverged,
                Array.Empty<string>(),
                Array.Empty<string>(),
                string.Join("\n", problems)
            );
        }

        IReadOnlyList<MigrationRecord> applied;
        await using (var db = await dataSource.OpenAsync(ct).ConfigureAwait(false))
        {
            await db.BeginAsync(ct).ConfigureAwait(false);
            await MigrationHistory.EnsureTableAsync(db, ct).ConfigureAwait(false);
            applied = await MigrationHistory.GetAppliedAsync(db, ct).ConfigureAwait(false);
            await db.CommitAsync(ct).ConfigureAwait(false);
        }

        var divergence = DetectDivergence(chain, applied);
        if (divergence is not null)
        {
            return new StatusResult(
                MigrationState.Diverged,
                Array.Empty<string>(),
                applied.Select(a => a.Id).ToList(),
                divergence
            );
        }

        var appliedIds = new HashSet<string>(applied.Select(a => a.Id), StringComparer.Ordinal);
        var pending = chain
            .Migrations.Where(m => !appliedIds.Contains(m.Id))
            .Select(m => m.Id)
            .ToList();
        if (pending.Count > 0)
        {
            return new StatusResult(
                MigrationState.Pending,
                pending,
                applied.Select(a => a.Id).ToList(),
                null
            );
        }

        // No pending: check for uncaptured drift (current model vs the head's recorded snapshot).
        var head = chain.Head?.PostSnapshot ?? SchemaSnapshotRegistry.Empty;
        var drift = SchemaDiffer.Diff(head, current);
        if (!drift.IsEmpty)
        {
            return new StatusResult(
                MigrationState.Drift,
                Array.Empty<string>(),
                applied.Select(a => a.Id).ToList(),
                "Schema changed since the last migration — run 'migration create'."
            );
        }

        return new StatusResult(
            MigrationState.UpToDate,
            Array.Empty<string>(),
            applied.Select(a => a.Id).ToList(),
            null
        );
    }

    private static string? DetectDivergence(
        MigrationChain chain,
        IReadOnlyList<MigrationRecord> applied
    )
    {
        var byId = chain.Migrations.ToDictionary(m => m.Id, StringComparer.Ordinal);
        foreach (var rec in applied)
        {
            if (!byId.TryGetValue(rec.Id, out var migration))
            {
                return $"Applied migration {rec.Id} is not in the local chain (database is ahead or foreign).";
            }

            if (!string.Equals(rec.Hash, migration.ContentHash, StringComparison.Ordinal))
            {
                return $"Applied migration {rec.Id} was edited after apply (content hash mismatch).";
            }
        }

        return null;
    }
}
