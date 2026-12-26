using System.Data.Common;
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

    /// <summary>
    /// Creates an AOT-safe PostgreSQL <see cref="IDataSource"/> over the Npgsql slim builder
    /// (<see cref="NpgsqlSlimDataSourceBuilder"/>) — no dynamic JSON, no reflection-based mapping
    /// (research §2).
    /// </summary>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <returns>An open-able data source.</returns>
    public static IDataSource CreateDataSource(string connectionString)
    {
        var builder = new NpgsqlSlimDataSourceBuilder(connectionString);
        builder.EnableArrays(); // collections travel as one array per column

        return new PostgreSqlDataSource(builder.Build(), NamesTimeLimit(connectionString));
    }

    // Read from the text: the driver answers its default for a limit that is not written.
    private static bool NamesTimeLimit(string connectionString)
    {
        var written = new DbConnectionStringBuilder { ConnectionString = connectionString };

        return written.ContainsKey("Command Timeout") || written.ContainsKey("CommandTimeout");
    }

    /// <summary>The PostgreSQL SQL dialect (identifiers, positional placeholders, capabilities).</summary>
    public static ISqlDialect Dialect => PostgreSqlDialect.Instance;

    /// <summary>
    /// Applies the generated initial schema (CREATE SCHEMA + CREATE TABLE for every registered entity)
    /// to the target database (spec FR-020/FR-045), after activating the extensions that the schema declares (043).
    /// Idempotent.
    /// </summary>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the schema has been applied.</returns>
    /// <exception cref="System.InvalidOperationException">
    /// An extension cannot be activated (<c>ORM252</c> to <c>ORM254</c>); nothing was changed.
    /// </exception>
    public static async ValueTask EnsureCreatedAsync(
        string connectionString,
        CancellationToken cancellationToken = default
    )
    {
        await using var dataSource = CreateDataSource(connectionString);
        await using var db = await dataSource.OpenAsync(cancellationToken).ConfigureAwait(false);

        await SchemaInitializer
            .EnsureCreatedAsync(db, DeclaredExtensions.ActivateAsync, cancellationToken)
            .ConfigureAwait(false);
    }
}
