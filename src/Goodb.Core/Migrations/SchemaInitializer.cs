using System;
using System.Collections.Generic;
using Goodb.Abstractions.Entities;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;

namespace Goodb.Core.Migrations;

/// <summary>
/// Applies the generated initial schema (spec FR-020/FR-045): for every registered
/// <see cref="IEntityBinding"/>, creates its module's database schema (once per distinct schema) and
/// its table from the prebuilt, schema-qualified <c>CREATE TABLE IF NOT EXISTS</c> DDL, and then the views that are
/// missing (099). Idempotent
/// (<c>IF NOT EXISTS</c>). Incremental diffing, rollback, and destructive-op guarding are later slices.
/// </summary>
public static class SchemaInitializer
{
    /// <summary>
    /// Creates the schemas and tables for all registered entity bindings within one transaction, which a failure rolls
    /// back. The session has to be in none of its own.
    /// </summary>
    /// <param name="db">An open driver session.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the schema has been applied.</returns>
    public static ValueTask EnsureCreatedAsync(
        IDbSession db,
        CancellationToken cancellationToken = default
    ) => EnsureCreatedAsync(db, static (_, _) => ValueTask.CompletedTask, cancellationToken);

    /// <summary>
    /// As the other overload, with what a provider has to make before the schemas and the tables, in the same transaction
    /// and under the same lock.
    /// </summary>
    /// <param name="db">An open driver session.</param>
    /// <param name="prepare">What is made first, as the extensions of a database.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the schema has been applied.</returns>
    public static async ValueTask EnsureCreatedAsync(
        IDbSession db,
        Func<IDbSession, CancellationToken, ValueTask> prepare,
        CancellationToken cancellationToken = default
    )
    {
        var bindings = EntityBindings.All();
        var views = InOrder(EntityBindings.Views());

        RefuseBindingsWithoutSql(bindings, views, db.Dialect);

        // Outside the try: a session that is in a transaction of the caller refuses this, and it stays the caller's.
        await db.BeginAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await CreateAsync(db, bindings, views, prepare, cancellationToken)
                .ConfigureAwait(false);

            await db.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Not with the token of the call, which may be what stopped it.
            await db.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    // A binding of a schema that runs on one database alone (GoodbDatabases) throws for another database when it is asked
    // for its SQL. Asked here, it does so before any statement runs.
    private static void RefuseBindingsWithoutSql(
        IReadOnlyCollection<IEntityBinding> bindings,
        IReadOnlyList<IViewBinding> views,
        DialectId dialect
    )
    {
        foreach (var binding in bindings)
        {
            _ = binding.CreateSchemaSql(dialect);
        }

        foreach (var view in views)
        {
            _ = view.CreateViewSql(dialect);
        }
    }

    // Inside the transaction of the caller of this method.
    private static async ValueTask CreateAsync(
        IDbSession db,
        IReadOnlyCollection<IEntityBinding> bindings,
        IReadOnlyList<IViewBinding> views,
        Func<IDbSession, CancellationToken, ValueTask> prepare,
        CancellationToken cancellationToken
    )
    {
        // Neither IF NOT EXISTS nor the look for missing tables is safe against another instance doing the same.
        await db.LockSchemaAsync(cancellationToken).ConfigureAwait(false);
        await prepare(db, cancellationToken).ConfigureAwait(false);

        // One CREATE SCHEMA per distinct module schema, rendered for the session's dialect by generated code
        // (empty when the dialect has no schema concept, e.g. SQLite — 005 D5). No dialect SQL lives here.
        var seenSchemas = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var binding in bindings)
        {
            // An external entity has none, and leaves its schema to those that manage a table of it.
            var schemaSql = binding.CreateSchemaSql(db.Dialect);

            if (!string.IsNullOrEmpty(schemaSql) && seenSchemas.Add(binding.Schema))
            {
                await db.ExecuteAsync(
                        new AdmittedStatement(new SqlStatement(schemaSql)),
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }
        }

        // Like every constraint, a foreign key comes with its table: one that exists is left as it is, and changing
        // it belongs to a migration. So what is missing has to be known before the tables are created.
        var missing = await MissingTablesAsync(db, bindings, cancellationToken)
            .ConfigureAwait(false);

        foreach (var binding in bindings)
        {
            var tableSql = binding.CreateTableSql(db.Dialect);

            if (!string.IsNullOrEmpty(tableSql))
            {
                await db.ExecuteAsync(
                        new AdmittedStatement(new SqlStatement(tableSql)),
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }
        }

        foreach (var binding in missing)
        {
            await ExecuteAsync(db, binding.AddForeignKeysSql(db.Dialect), cancellationToken)
                .ConfigureAwait(false);

            await ExecuteAsync(db, binding.AddPolicySql(db.Dialect), cancellationToken)
                .ConfigureAwait(false);
        }

        // An index is found by its name, so that of a table that was there is created too when it is missing.
        foreach (var binding in bindings)
        {
            await ExecuteAsync(db, binding.AddIndexesSql(db.Dialect), cancellationToken)
                .ConfigureAwait(false);
        }

        await CreateMissingViewsAsync(db, views, cancellationToken).ConfigureAwait(false);
    }

    // One that is there is left as it is, as a table is, unless it shows what row level security holds back.
    private static async ValueTask CreateMissingViewsAsync(
        IDbSession db,
        IReadOnlyList<IViewBinding> views,
        CancellationToken cancellationToken
    )
    {
        foreach (var view in views)
        {
            var isThere = await HasRowAsync(db, view.ViewExistsSql(db.Dialect), cancellationToken)
                .ConfigureAwait(false);

            var sql = isThere
                ? view.RefuseRowSecuritySql(db.Dialect)
                : view.CreateViewSql(db.Dialect);

            await ExecuteAsync(db, sql, cancellationToken).ConfigureAwait(false);
        }
    }

    // Each view after those that it reads. None reads itself, which the build refuses.
    private static List<IViewBinding> InOrder(IReadOnlyCollection<IViewBinding> views)
    {
        var ordered = new List<IViewBinding>(views.Count);
        var added = new HashSet<IViewBinding>(ReferenceEqualityComparer.Instance);

        foreach (var view in views)
        {
            Add(view);
        }

        return ordered;

        void Add(IViewBinding view)
        {
            if (!added.Add(view))
            {
                return;
            }

            foreach (var read in view.ReadsViews)
            {
                Add(read);
            }

            ordered.Add(view);
        }
    }

    private static async ValueTask ExecuteAsync(
        IDbSession db,
        string sql,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrEmpty(sql))
        {
            return;
        }

        await db.ExecuteAsync(new AdmittedStatement(new SqlStatement(sql)), cancellationToken)
            .ConfigureAwait(false);
    }

    // The tables that are not there yet and get something after they are created.
    private static async ValueTask<List<IEntityBinding>> MissingTablesAsync(
        IDbSession db,
        IReadOnlyCollection<IEntityBinding> bindings,
        CancellationToken cancellationToken
    )
    {
        var missing = new List<IEntityBinding>();

        foreach (var binding in bindings)
        {
            if (
                string.IsNullOrEmpty(binding.AddForeignKeysSql(db.Dialect))
                && string.IsNullOrEmpty(binding.AddPolicySql(db.Dialect))
            )
            {
                continue;
            }

            var isThere = await HasRowAsync(
                    db,
                    binding.TableExistsSql(db.Dialect),
                    cancellationToken
                )
                .ConfigureAwait(false);

            if (!isThere)
            {
                missing.Add(binding);
            }
        }

        return missing;
    }

    private static async ValueTask<bool> HasRowAsync(
        IDbSession db,
        string question,
        CancellationToken cancellationToken
    )
    {
        var rows = db.QueryAsync(
            new AdmittedStatement(new SqlStatement(question)),
            static reader => reader.GetValue<int>(0),
            cancellationToken
        );

        await foreach (var _ in rows.ConfigureAwait(false))
        {
            return true;
        }

        return false;
    }
}
