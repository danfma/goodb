using Goodb.Abstractions.Providers;
using Goodb.Migrations.History;

namespace Goodb.Migrations.Baseline;

/// <summary>
/// Records the first migration of a directory as applied, for a database that already has what it creates (027).
/// </summary>
internal static class BaselineRecorder
{
    public static async ValueTask<BaselineResult> RecordAsync(
        IDataSource dataSource,
        string migrationsDir,
        CancellationToken ct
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

        var result = await RecordInTransactionAsync(db, chain.Migrations[0], ct)
            .ConfigureAwait(false);

        if (result.Refusal is null)
        {
            await db.CommitAsync(ct).ConfigureAwait(false);
        }
        else
        {
            // Not with the token of the call, which may have stopped since the refusal was reached.
            await db.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }

        return result;
    }

    // The caller commits, or rolls back on a refusal.
    private static async ValueTask<BaselineResult> RecordInTransactionAsync(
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

    private static BaselineResult Refused(string why) => new(null, Array.Empty<string>(), why);
}
