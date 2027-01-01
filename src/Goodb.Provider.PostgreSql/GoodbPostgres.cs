using System;
using System.Data.Common;
using System.Runtime.CompilerServices;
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
    /// <summary>
    /// A session over a connection that the application opened, in its transaction when one is given (051). Disposing the
    /// session closes and disposes nothing that it did not begin, and Goodb never commits nor rolls back the transaction,
    /// but for a unit that cannot be rolled back alone, as one left while a reader of the application runs: the
    /// connection is then closed, with nothing of the transaction saved. In a transaction,
    /// <see cref="ISession.BeginTransactionAsync(CancellationToken)"/> throws, and <see cref="ISession.JoinOrBeginTransactionAsync"/> sets a
    /// savepoint. Give the transaction that the connection is in: the driver runs every command in it, and Goodb cannot ask
    /// for it.
    /// </summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">Its transaction, if it is in one.</param>
    /// <returns>A session.</returns>
    /// <exception cref="InvalidOperationException">
    /// The connection is not open or runs a reader, or the transaction has ended.
    /// </exception>
    /// <exception cref="ArgumentException">The transaction is one of another connection.</exception>
    public static ISession CreateSession(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction = null
    ) => CreateSession(connection, transaction, new PostgreSqlOptions());

    /// <summary>
    /// A session over a connection of the application, as
    /// <see cref="CreateSession(NpgsqlConnection, NpgsqlTransaction?)"/>, with options.
    /// </summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">Its transaction, or <see langword="null"/>.</param>
    /// <param name="options">
    /// What is logged. What it says of roles and policies has no effect here: without session values a table with a policy
    /// is refused.
    /// </param>
    /// <returns>A session.</returns>
    [OverloadResolutionPriority(1)]
    public static ISession CreateSession(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        PostgreSqlOptions options
    ) => CreateSession(connection, transaction, Array.Empty<ISessionValues>(), options);

    /// <summary>
    /// A session over a connection of the application that was given session values (067), as those that
    /// <see cref="ISessionFactory.OpenSessionAsync(ISessionValues, CancellationToken)"/> takes. Goodb writes none of them:
    /// the application sets each in its transaction, and in front of every statement that depends on them Goodb
    /// compares the settings and refuses one that is missing or different, with <see cref="InvalidOperationException"/>. It
    /// does so in the round trip of the statement.
    /// </summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction in which the application sets the values.</param>
    /// <param name="values">The values that the application sets.</param>
    /// <returns>A session.</returns>
    /// <exception cref="ArgumentException">
    /// There is no transaction, or the transaction is one of another connection.
    /// </exception>
    public static ISession CreateSession(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        ISessionValues values
    ) => CreateSession(connection, transaction, values, new PostgreSqlOptions());

    /// <summary>
    /// A session over a connection of the application with session values, as
    /// <see cref="CreateSession(NpgsqlConnection, NpgsqlTransaction?, ISessionValues)"/>, with options.
    /// </summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction in which the application sets the values.</param>
    /// <param name="values">The values that the application sets.</param>
    /// <param name="options">What is logged, and whether a role that no policy holds is let through.</param>
    /// <returns>A session.</returns>
    public static ISession CreateSession(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        ISessionValues values,
        PostgreSqlOptions options
    )
    {
        ArgumentNullException.ThrowIfNull(values);

        return CreateSession(connection, transaction, [values], options);
    }

    /// <summary>
    /// A session over a connection of the application with the values of several modules, as
    /// <see cref="CreateSession(NpgsqlConnection, NpgsqlTransaction?, ISessionValues)"/>.
    /// </summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction in which the application sets the values.</param>
    /// <param name="values">One record for each module.</param>
    /// <returns>A session.</returns>
    public static ISession CreateSession(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        IReadOnlyList<ISessionValues> values
    ) => CreateSession(connection, transaction, values, new PostgreSqlOptions());

    /// <summary>
    /// A session over a connection of the application with the values of several modules, with options.
    /// </summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction in which the application sets the values.</param>
    /// <param name="values">One record for each module.</param>
    /// <param name="options">What is logged, and whether a role that no policy holds is let through.</param>
    /// <returns>A session.</returns>
    public static ISession CreateSession(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        IReadOnlyList<ISessionValues> values,
        PostgreSqlOptions options
    )
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(options);

        return ConfiguredSession.Over(
            settings => AdoptedSession(connection, transaction, settings, options),
            Dialect,
            options,
            values
        );
    }

    private static PostgreSqlSession AdoptedSession(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        IReadOnlyList<SessionSetting> settings,
        PostgreSqlOptions options
    )
    {
        // Out of a transaction, what the application set would be gone before the statement that reads it.
        if (settings.Count > 0 && transaction is null)
        {
            throw new ArgumentException(
                "A session with values needs the transaction in which the application sets them.",
                nameof(transaction)
            );
        }

        var callers = CallersConnection.Adopt(
            connection,
            transaction,
            AppliedSettings.Of(settings)
        );

        return new PostgreSqlSession(
            connection,
            NamesTimeLimit(connection.ConnectionString),
            settings: [],
            new PolicyCheck(options.DangerouslyAllowRoleThatBypassesPolicies),
            callers
        );
    }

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

    /// <summary>Creates a session factory with options.</summary>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <param name="options">What is logged, and what is asked of the policies of the database.</param>
    /// <returns>A session factory.</returns>
    public static ISessionFactory CreateSessionFactory(
        string connectionString,
        PostgreSqlOptions options
    ) => new SessionFactory(CreateDataSource(connectionString, options));

    /// <summary>Creates a session factory with options over a data source of the driver.</summary>
    /// <param name="dataSource">
    /// The data source, as for <see cref="CreateDataSource(NpgsqlDataSource)"/>, which stays the caller's to dispose.
    /// </param>
    /// <param name="options">What is logged, and what is asked of the policies of the database.</param>
    /// <returns>A session factory.</returns>
    public static ISessionFactory CreateSessionFactory(
        NpgsqlDataSource dataSource,
        PostgreSqlOptions options
    ) => new SessionFactory(CreateDataSource(dataSource, options));

    /// <summary>
    /// Creates an AOT-safe PostgreSQL <see cref="IDataSource"/> over the Npgsql slim builder
    /// (<see cref="NpgsqlSlimDataSourceBuilder"/>) — no dynamic JSON, no reflection-based mapping
    /// (research §2). <c>SSL Mode</c> means what it means to Npgsql: without one, the connection is encrypted
    /// when the server offers it.
    /// </summary>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <returns>An open-able data source.</returns>
    public static IDataSource CreateDataSource(string connectionString) =>
        CreateDataSource(connectionString, new PostgreSqlOptions());

    /// <summary>
    /// Creates a data source as <see cref="CreateDataSource(string)"/> does, with options. Given to
    /// <see cref="EnsureCreatedAsync(IDataSource, CancellationToken)"/>, its statements are logged too.
    /// </summary>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <param name="options">What is logged, and what is asked of the policies of the database.</param>
    /// <returns>An open-able data source.</returns>
    public static IDataSource CreateDataSource(string connectionString, PostgreSqlOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var builder = new NpgsqlSlimDataSourceBuilder(connectionString);
        builder.EnableArrays(); // collections travel as one array per column
        builder.EnableTransportSecurity(); // without it, "prefer" connects in clear text and says nothing

        return ConfiguredDataSource.Over(
            () =>
                new PostgreSqlDataSource(
                    builder.Build(),
                    NamesTimeLimit(connectionString),
                    ownsDataSource: true,
                    new PolicyCheck(options.DangerouslyAllowRoleThatBypassesPolicies),
                    // Built here with arrays.
                    arrays: null
                ),
            Dialect,
            options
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
    /// <returns>
    /// An open-able data source. Without arrays, every session that is opened from it throws
    /// <see cref="InvalidOperationException"/>.
    /// </returns>
    public static IDataSource CreateDataSource(NpgsqlDataSource dataSource) =>
        CreateDataSource(dataSource, new PostgreSqlOptions());

    /// <summary>Creates a data source as <see cref="CreateDataSource(NpgsqlDataSource)"/> does, with options.</summary>
    /// <param name="dataSource">
    /// The data source, as for <see cref="CreateDataSource(NpgsqlDataSource)"/>, which stays the caller's to dispose.
    /// </param>
    /// <param name="options">What is logged, and what is asked of the policies of the database.</param>
    /// <returns>An open-able data source.</returns>
    public static IDataSource CreateDataSource(
        NpgsqlDataSource dataSource,
        PostgreSqlOptions options
    )
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(options);

        return ConfiguredDataSource.Over(
            () =>
                new PostgreSqlDataSource(
                    dataSource,
                    NamesTimeLimit(dataSource.ConnectionString),
                    ownsDataSource: false,
                    new PolicyCheck(options.DangerouslyAllowRoleThatBypassesPolicies),
                    new ArraySupport()
                ),
            Dialect,
            options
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
    /// An extension cannot be activated (<c>ORM252</c> to <c>ORM254</c>), or a role that a policy names is not in the
    /// database (<c>ORM523</c>), or the server is older than the views of the schema need (<c>ORM690</c>); nothing was
    /// changed.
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
            .EnsureCreatedAsync(
                db,
                static async (session, token) =>
                {
                    // Before anything is changed.
                    await DeclaredViews.RequireAsync(session, token).ConfigureAwait(false);
                    await DeclaredRoles.RequireAsync(session, token).ConfigureAwait(false);
                    await DeclaredExtensions.ActivateAsync(session, token).ConfigureAwait(false);
                },
                cancellationToken
            )
            .ConfigureAwait(false);
    }
}
