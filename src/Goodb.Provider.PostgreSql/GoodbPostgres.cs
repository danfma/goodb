using System;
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

    /// <summary>Creates a session factory over a data source of the driver that the application configured.</summary>
    /// <param name="dataSource">
    /// The data source, as for <see cref="CreateDataSource(NpgsqlDataSource)"/>, which stays the caller's to dispose.
    /// </param>
    /// <returns>A session factory.</returns>
    public static ISessionFactory CreateSessionFactory(NpgsqlDataSource dataSource) =>
        new SessionFactory(CreateDataSource(dataSource));

    /// <summary>Creates a session factory with options, as for logging the SQL.</summary>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <param name="options">The options.</param>
    /// <returns>A session factory.</returns>
    public static ISessionFactory CreateSessionFactory(
        string connectionString,
        SessionOptions options
    ) => new SessionFactory(CreateDataSource(connectionString, options));

    /// <summary>Creates a session factory with options over a data source of the driver.</summary>
    /// <param name="dataSource">
    /// The data source, as for <see cref="CreateDataSource(NpgsqlDataSource)"/>, which stays the caller's to dispose.
    /// </param>
    /// <param name="options">The options.</param>
    /// <returns>A session factory.</returns>
    public static ISessionFactory CreateSessionFactory(
        NpgsqlDataSource dataSource,
        SessionOptions options
    ) => new SessionFactory(CreateDataSource(dataSource, options));

    /// <summary>
    /// Creates a data source as <see cref="CreateDataSource(string)"/> does, with options. Given to
    /// <see cref="EnsureCreatedAsync(IDataSource, CancellationToken)"/>, its statements are logged too.
    /// </summary>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <param name="options">The options.</param>
    /// <returns>An open-able data source.</returns>
    public static IDataSource CreateDataSource(string connectionString, SessionOptions options)
    {
        // Before the data source of the driver is built, which nothing would dispose.
        ArgumentNullException.ThrowIfNull(options);

        return ConfiguredDataSource.Over(CreateDataSource(connectionString), Dialect, options);
    }

    /// <summary>Creates a data source as <see cref="CreateDataSource(NpgsqlDataSource)"/> does, with options.</summary>
    /// <param name="dataSource">The data source of the driver, which stays the caller's to dispose.</param>
    /// <param name="options">The options.</param>
    /// <returns>An open-able data source.</returns>
    public static IDataSource CreateDataSource(
        NpgsqlDataSource dataSource,
        SessionOptions options
    ) => ConfiguredDataSource.Over(CreateDataSource(dataSource), Dialect, options);

    /// <summary>
    /// Creates a session factory over a data source of the driver, with what it asks of the policies of the database (041).
    /// </summary>
    /// <param name="dataSource">
    /// The data source, as for <see cref="CreateDataSource(NpgsqlDataSource)"/>, which stays the caller's to dispose.
    /// </param>
    /// <param name="policies">What is asked of the role and the policies.</param>
    /// <returns>A session factory.</returns>
    public static ISessionFactory CreateSessionFactory(
        NpgsqlDataSource dataSource,
        PostgreSqlPolicyOptions policies
    ) => new SessionFactory(CreateDataSource(dataSource, policies));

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
    /// (research §2). <c>SSL Mode</c> means what it means to Npgsql: without one, the connection is encrypted
    /// when the server offers it.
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
        builder.EnableTransportSecurity(); // without it, "prefer" connects in clear text and says nothing

        return new PostgreSqlDataSource(
            builder.Build(),
            NamesTimeLimit(connectionString),
            ownsDataSource: true,
            policies
        );
    }

    /// <summary>
    /// Creates an <see cref="IDataSource"/> over a data source of the driver that the application configured, for what
    /// a connection string does not say, such as certificates and passwords that change, or to share its connections.
    /// </summary>
    /// <param name="dataSource">
    /// The data source, which stays the caller's to dispose. One built with <see cref="NpgsqlSlimDataSourceBuilder"/> needs
    /// <see cref="NpgsqlSlimDataSourceBuilder.EnableArrays"/>, and
    /// <see cref="NpgsqlSlimDataSourceBuilder.EnableTransportSecurity"/> to encrypt.
    /// </param>
    /// <returns>An open-able data source.</returns>
    public static IDataSource CreateDataSource(NpgsqlDataSource dataSource) =>
        CreateDataSource(dataSource, new PostgreSqlPolicyOptions());

    /// <summary>
    /// Creates a data source over one of the driver, with what it asks of the policies of the database (041).
    /// </summary>
    /// <param name="dataSource">
    /// The data source, as for <see cref="CreateDataSource(NpgsqlDataSource)"/>, which stays the caller's to dispose.
    /// </param>
    /// <param name="policies">What is asked of the role and the policies.</param>
    /// <returns>An open-able data source.</returns>
    public static IDataSource CreateDataSource(
        NpgsqlDataSource dataSource,
        PostgreSqlPolicyOptions policies
    )
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(policies);

        return new PostgreSqlDataSource(
            dataSource,
            NamesTimeLimit(dataSource.ConnectionString),
            ownsDataSource: false,
            policies
        );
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
        await EnsureCreatedAsync(dataSource, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Applies the generated initial schema, as <see cref="EnsureCreatedAsync(string, CancellationToken)"/> does, over a
    /// data source that stays open.
    /// </summary>
    /// <param name="dataSource">A data source of this provider, as the sessions are opened from.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the schema has been applied.</returns>
    /// <exception cref="System.InvalidOperationException">
    /// An extension cannot be activated (<c>ORM252</c> to <c>ORM254</c>); nothing was changed.
    /// </exception>
    public static async ValueTask EnsureCreatedAsync(
        IDataSource dataSource,
        CancellationToken cancellationToken = default
    )
    {
        await using var db = await dataSource.OpenAsync(cancellationToken).ConfigureAwait(false);

        await SchemaInitializer
            .EnsureCreatedAsync(db, DeclaredExtensions.ActivateAsync, cancellationToken)
            .ConfigureAwait(false);
    }
}
