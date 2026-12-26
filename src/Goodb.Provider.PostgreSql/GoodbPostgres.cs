using System.Threading;
using System.Threading.Tasks;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Sessions;
using Goodb.Core.Migrations;
using Goodb.Core.Persistence;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>Entry point for the PostgreSQL provider adapter (spec FR-024).</summary>
public static class GoodbPostgres
{
    /// <summary>Creates a session factory over an AOT-safe PostgreSQL data source.</summary>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <returns>A session factory.</returns>
    public static ISessionFactory CreateSessionFactory(string connectionString) =>
        new SessionFactory(CreateDataSource(connectionString));

    /// <summary>Creates a session factory with what it asks of the policies of the database (041).</summary>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <param name="policies">What is asked of the role and the policies.</param>
    /// <returns>A session factory.</returns>
    public static ISessionFactory CreateSessionFactory(
        string connectionString,
        PostgreSqlPolicyOptions policies
    ) => new SessionFactory(CreateDataSource(connectionString, policies));

    /// <summary>
    /// Creates an AOT-safe PostgreSQL <see cref="IDataSource"/> over the Npgsql slim builder
    /// (<see cref="NpgsqlSlimDataSourceBuilder"/>) — no dynamic JSON, no reflection-based mapping
    /// (research §2).
    /// </summary>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <returns>An open-able data source.</returns>
    public static IDataSource CreateDataSource(string connectionString) =>
        CreateDataSource(connectionString, new PostgreSqlPolicyOptions());

    /// <summary>Creates a data source with what it asks of the policies of the database (041).</summary>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <param name="policies">What is asked of the role and the policies.</param>
    /// <returns>An open-able data source.</returns>
    public static IDataSource CreateDataSource(
        string connectionString,
        PostgreSqlPolicyOptions policies
    )
    {
        ArgumentNullException.ThrowIfNull(policies);

        var builder = new NpgsqlSlimDataSourceBuilder(connectionString);
        builder.EnableArrays(); // collections travel as one array per column

        return new PostgreSqlDataSource(builder.Build(), policies);
    }

    /// <summary>The PostgreSQL SQL dialect (identifiers, positional placeholders, capabilities).</summary>
    public static ISqlDialect Dialect => PostgreSqlDialect.Instance;

    /// <summary>
    /// Applies the generated initial schema (CREATE SCHEMA + CREATE TABLE for every registered entity)
    /// to the target database (spec FR-020/FR-045). Idempotent.
    /// </summary>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the schema has been applied.</returns>
    public static async ValueTask EnsureCreatedAsync(
        string connectionString,
        CancellationToken cancellationToken = default
    )
    {
        await using var dataSource = CreateDataSource(connectionString);
        await using var db = await dataSource.OpenAsync(cancellationToken).ConfigureAwait(false);
        await SchemaInitializer.EnsureCreatedAsync(db, cancellationToken).ConfigureAwait(false);
    }
}
