using System.Data.Common;
using System.Text;
using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Migrations.Baseline;
using Goodb.Migrations.History;
using Goodb.Migrations.MigrationDdl;

namespace Goodb.Migrations;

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

/// <summary>Result of <see cref="MigrationRunner.ApplyAsync(IDataSource, string, bool, CancellationToken)"/>.</summary>
public sealed record ApplyResult(
    IReadOnlyList<string> Applied,
    bool BlockedDestructive,
    string? Refusal
);

/// <summary>Result of <see cref="MigrationRunner.BaselineAsync"/>.</summary>
/// <param name="Recorded">The id of the migration recorded as applied, or <see langword="null"/> when refused.</param>
/// <param name="ConstraintsNotFound">The constraints of the migration that the database has none of by name.</param>
/// <param name="Refusal">Why nothing was recorded, or <see langword="null"/>.</param>
public sealed record BaselineResult(
    string? Recorded,
    IReadOnlyList<string> ConstraintsNotFound,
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
    // PostgreSQL's SQLSTATE for foreign_key_violation; apply targets PostgreSQL only.
    private const string ForeignKeyViolation = "23503";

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

        foreach (var statement in renderer.RenderAll(migration.Operations))
        {
            sb.AppendLine(
                statement.Sql is null
                    ? $"-- unsupported for {dialect}: {statement.Operation.GetType().Name}"
                    : statement.Sql + ";"
            );
        }

        return sb.ToString();
    }

    /// <summary>Applies pending migrations to the target database in order, transactionally.</summary>
    public static ValueTask<ApplyResult> ApplyAsync(
        IDataSource dataSource,
        string migrationsDir,
        bool allowDestructive = false,
        CancellationToken ct = default
    ) => ApplyAsync(dataSource, migrationsDir, allowDestructive, static _ => { }, ct);

    /// <summary>The same, telling the caller of each migration as it is committed.</summary>
    /// <param name="dataSource">The database.</param>
    /// <param name="migrationsDir">Directory holding migration artifacts.</param>
    /// <param name="allowDestructive">Whether a migration that drops something may run.</param>
    /// <param name="onApplied">
    /// Told the id of each migration once it is committed, so that a caller knows what stays applied when a later one
    /// throws and there is no result to read it from.
    /// </param>
    /// <param name="ct">Cancellation token.</param>
    public static async ValueTask<ApplyResult> ApplyAsync(
        IDataSource dataSource,
        string migrationsDir,
        bool allowDestructive,
        Action<string> onApplied,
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

            applied = await ReadHistoryAsync(db, ct).ConfigureAwait(false);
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

            var (ran, refusal) = await ApplyOneAsync(dataSource, chain, migration, ct)
                .ConfigureAwait(false);

            if (refusal is not null)
            {
                return new ApplyResult(done, false, refusal);
            }

            if (ran)
            {
                done.Add(migration.Id);
                onApplied(migration.Id);
            }
        }

        return new ApplyResult(done, false, null);
    }

    // Creates the history table if it is not there.
    private static async ValueTask<IReadOnlyList<MigrationRecord>> ReadHistoryAsync(
        IDbSession db,
        CancellationToken ct
    )
    {
        await db.BeginAsync(ct).ConfigureAwait(false);
        await db.LockSchemaAsync(ct).ConfigureAwait(false);
        await MigrationHistory.EnsureTableAsync(db, ct).ConfigureAwait(false);
        var applied = await MigrationHistory.GetAppliedAsync(db, ct).ConfigureAwait(false);
        await db.CommitAsync(ct).ConfigureAwait(false);

        return applied;
    }

    // Without waiting for whoever is changing the schema, which a status only reads: each migration commits together
    // with its record. A database without the table gets it as any other reader of the history does.
    private static async ValueTask<IReadOnlyList<MigrationRecord>> PeekHistoryAsync(
        IDbSession db,
        CancellationToken ct
    )
    {
        var isThere =
            db.Dialect == DialectId.PostgreSql
            && await MigrationHistory.ExistsAsync(db, ct).ConfigureAwait(false);

        return isThere
            ? await MigrationHistory.GetAppliedAsync(db, ct).ConfigureAwait(false)
            : await ReadHistoryAsync(db, ct).ConfigureAwait(false);
    }

    // In one transaction with its history record, unless another process has run it since the history was read.
    // Returns why the database does not allow it.
    private static async ValueTask<(bool Ran, string? Refusal)> ApplyOneAsync(
        IDataSource dataSource,
        MigrationChain chain,
        Migration migration,
        CancellationToken ct
    )
    {
        await using var db = await dataSource.OpenAsync(ct).ConfigureAwait(false);
        var statements = MigrationDdlRenderers.For(db.Dialect).RenderAll(migration.Operations);
        await db.BeginAsync(ct).ConfigureAwait(false);

        try
        {
            await db.LockSchemaAsync(ct).ConfigureAwait(false);
            var recorded = await MigrationHistory.GetAppliedAsync(db, ct).ConfigureAwait(false);

            if (recorded.Any(x => x.Id == migration.Id))
            {
                await db.RollbackAsync(ct).ConfigureAwait(false);

                return (false, DetectDivergence(chain, recorded));
            }

            foreach (var statement in statements)
            {
                var sql =
                    statement.Sql
                    ?? throw new NotSupportedException(
                        $"Operation {statement.Operation.GetType().Name} is not supported for dialect {db.Dialect}."
                    );

                try
                {
                    await db.ExecuteAsync(new PreparedStatement(sql), ct).ConfigureAwait(false);
                }
                catch (DbException exception)
                    when (exception.SqlState == ForeignKeyViolation
                        && statement.ForeignKey is { } foreignKey
                    )
                {
                    await db.RollbackAsync(ct).ConfigureAwait(false);

                    return (false, Orphans(migration, foreignKey, exception.Message));
                }
            }

            await MigrationHistory.RecordAsync(db, migration, ct).ConfigureAwait(false);

            await db.CommitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            await db.RollbackAsync(ct).ConfigureAwait(false);
            throw;
        }

        return (true, null);
    }

    private static string Orphans(
        Migration migration,
        ForeignKeyAddition foreignKey,
        string databaseMessage
    )
    {
        var column = $"child.\"{foreignKey.Column}\"";
        var key = $"parent.\"{foreignKey.ReferencedColumn}\"";

        return $"Migration {migration.Id} '{migration.Name}' was not applied: table {foreignKey.Table} has rows whose "
            + $"\"{foreignKey.Column}\" matches no row of {foreignKey.ReferencedTable}, so foreign key "
            + $"\"{foreignKey.Constraint}\" cannot be added. Nothing of this migration was changed. Fix those rows and "
            + "apply again. This query finds them:\n"
            + $"SELECT child.* FROM {foreignKey.Table} AS child LEFT JOIN {foreignKey.ReferencedTable} AS parent "
            + $"ON {key} = {column} WHERE {column} IS NOT NULL AND {key} IS NULL;\n"
            + databaseMessage;
    }

    /// <summary>
    /// Records the first migration as applied without running it, for a database that already has its tables (027).
    /// Refuses, changing nothing, when the history has a migration, or when a table or a column of the migration is not
    /// in the database. Types are not compared.
    /// </summary>
    public static async ValueTask<BaselineResult> BaselineAsync(
        IDataSource dataSource,
        string migrationsDir,
        CancellationToken ct = default
    )
    {
        var chain = MigrationChain.Load(migrationsDir);
        var problems = chain.Validate();

        if (problems.Count > 0)
        {
            return Refused(string.Join("\n", problems));
        }

        if (chain.Migrations.Count == 0)
        {
            return Refused(
                $"There is no migration in '{migrationsDir}' — run 'migration create' first."
            );
        }

        await using var db = await dataSource.OpenAsync(ct).ConfigureAwait(false);

        if (db.Dialect != DialectId.PostgreSql)
        {
            return Refused(
                $"Baseline targets PostgreSQL, as apply does; the session dialect is {db.Dialect}."
            );
        }

        // In one transaction, so that a refusal leaves not even the history table behind.
        await db.BeginAsync(ct).ConfigureAwait(false);
        await db.LockSchemaAsync(ct).ConfigureAwait(false);
        var result = await RecordBaselineAsync(db, chain.Migrations[0], ct).ConfigureAwait(false);

        if (result.Refusal is null)
        {
            await db.CommitAsync(ct).ConfigureAwait(false);
        }
        else
        {
            await db.RollbackAsync(ct).ConfigureAwait(false);
        }

        return result;
    }

    private static BaselineResult Refused(string why) => new(null, Array.Empty<string>(), why);

    // The caller commits, or rolls back on a refusal.
    private static async ValueTask<BaselineResult> RecordBaselineAsync(
        IDbSession db,
        Migration first,
        CancellationToken ct
    )
    {
        await MigrationHistory.EnsureTableAsync(db, ct).ConfigureAwait(false);
        var applied = await MigrationHistory.GetAppliedAsync(db, ct).ConfigureAwait(false);

        if (applied.Count > 0)
        {
            return Refused(
                $"The history already has migration {applied[0].Id}: a baseline is only for a database without one."
            );
        }

        var missing = await PostgreSqlCatalog
            .MissingAsync(db, first.PostSnapshot, ct)
            .ConfigureAwait(false);

        if (missing.Count > 0)
        {
            return Refused(
                $"Migration {first.Id} '{first.Name}' was not recorded, because the database does not have:\n  "
                    + string.Join("\n  ", missing)
            );
        }

        var constraints = await PostgreSqlCatalog
            .UnnamedConstraintsAsync(db, first.PostSnapshot, ct)
            .ConfigureAwait(false);

        await MigrationHistory.RecordAsync(db, first, ct).ConfigureAwait(false);

        return new BaselineResult(first.Id, constraints, null);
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
            applied = await PeekHistoryAsync(db, ct).ConfigureAwait(false);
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

        if (!drift.IsEmpty || drift.Unsupported.Count > 0)
        {
            return new StatusResult(
                MigrationState.Drift,
                Array.Empty<string>(),
                applied.Select(a => a.Id).ToList(),
                Drift(drift)
            );
        }

        return new StatusResult(
            MigrationState.UpToDate,
            Array.Empty<string>(),
            applied.Select(a => a.Id).ToList(),
            null
        );
    }

    // What `create` would write, and what it could not.
    private static string Drift(SchemaDiff drift)
    {
        var summary = drift.IsEmpty
            ? "Schema changed since the last migration in ways no migration can express; handle manually."
            : "Schema changed since the last migration — run 'migration create'.";

        return string.Join("\n", [summary, .. drift.Unsupported.Select(x => "! " + x.Description)]);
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
