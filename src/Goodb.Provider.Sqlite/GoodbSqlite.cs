using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Sessions;
using Goodb.Core.Migrations;
using Goodb.Core.Persistence;
using Microsoft.Data.Sqlite;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// Entry point for the SQLite provider adapter (spec 005 FR-001/FR-002). AOT-friendly: it uses
/// <c>Microsoft.Data.Sqlite.Core</c> with the static <c>e_sqlite3</c> bundle and initializes the native
/// provider explicitly via <see cref="SQLitePCL.Batteries_V2.Init"/> (no reflective auto-discovery —
/// mirroring the Npgsql-slim discipline, research D11). Supports file and shared in-memory databases; no
/// Docker. Minimum engine: SQLite 3.35 (for <c>RETURNING</c>), and 3.41 where a query takes a
/// <c>List&lt;Bytes&gt;</c> (for <c>unhex</c>); the bundle ships a newer build.
/// </summary>
public static class GoodbSqlite
{
    static GoodbSqlite() => SQLitePCL.Batteries_V2.Init();

    /// <summary>
    /// A session over a connection that the application opened, in its transaction when one is given (051). Disposing the
    /// session closes and disposes nothing that it did not begin, and Goodb never commits nor rolls back the transaction,
    /// but for a unit whose savepoint is gone: the whole transaction is then rolled back. In a transaction, <see cref="ISession.BeginTransactionAsync(CancellationToken)"/> throws, and
    /// <see cref="ISession.JoinOrBeginTransactionAsync"/> sets a savepoint.
    /// </summary>
    /// <param name="connection">
    /// The open connection. The session puts on it the functions that the generated SQL calls and turns foreign keys on;
    /// the functions that the schema declares are the application's to register.
    /// </param>
    /// <param name="transaction">Its transaction, if it is in one.</param>
    /// <returns>A session.</returns>
    /// <exception cref="InvalidOperationException">
    /// The connection is not open, runs a reader or is in a transaction that was not given, the transaction has ended, or
    /// foreign keys are off inside it.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The transaction is one of another connection, or the connection string turns foreign keys off.
    /// </exception>
    public static ISession CreateSession(
        SqliteConnection connection,
        SqliteTransaction? transaction = null
    ) => CreateSession(connection, transaction, new SqliteOptions());

    /// <summary>
    /// A session over a connection of the application, as
    /// <see cref="CreateSession(SqliteConnection, SqliteTransaction?)"/>, with options.
    /// </summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">Its transaction, or <see langword="null"/>.</param>
    /// <param name="options">
    /// What is logged. <see cref="SqliteOptions.ConfigureConnection"/> is of the connections that Goodb opens, and is not
    /// run on this one.
    /// </param>
    /// <returns>A session.</returns>
    [OverloadResolutionPriority(1)]
    public static ISession CreateSession(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        SqliteOptions options
    ) => CreateSession(connection, transaction, Array.Empty<ISessionValues>(), options);

    /// <summary>
    /// A session over a connection of the application that was given session values (067). SQLite has no settings and
    /// isolates nothing: a unit binds the value that it reads, as on a session of
    /// <see cref="ISessionFactory.OpenSessionAsync(ISessionValues, CancellationToken)"/>. A transaction is asked for as on
    /// PostgreSQL, so that a program means the same on both.
    /// </summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">Its transaction.</param>
    /// <param name="values">The values.</param>
    /// <returns>A session.</returns>
    /// <exception cref="ArgumentException">
    /// There is no transaction, or the transaction is one of another connection.
    /// </exception>
    public static ISession CreateSession(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        ISessionValues values
    ) => CreateSession(connection, transaction, values, new SqliteOptions());

    /// <summary>
    /// A session over a connection of the application with session values, as
    /// <see cref="CreateSession(SqliteConnection, SqliteTransaction?, ISessionValues)"/>, with options.
    /// </summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">Its transaction.</param>
    /// <param name="values">The values.</param>
    /// <param name="options">What is logged.</param>
    /// <returns>A session.</returns>
    public static ISession CreateSession(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        ISessionValues values,
        SqliteOptions options
    )
    {
        ArgumentNullException.ThrowIfNull(values);

        return CreateSession(connection, transaction, [values], options);
    }

    /// <summary>
    /// A session over a connection of the application with the values of several modules, as
    /// <see cref="CreateSession(SqliteConnection, SqliteTransaction?, ISessionValues)"/>.
    /// </summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">Its transaction.</param>
    /// <param name="values">One record for each module.</param>
    /// <returns>A session.</returns>
    public static ISession CreateSession(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        IReadOnlyList<ISessionValues> values
    ) => CreateSession(connection, transaction, values, new SqliteOptions());

    /// <summary>
    /// A session over a connection of the application with the values of several modules, with options.
    /// </summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">Its transaction.</param>
    /// <param name="values">One record for each module.</param>
    /// <param name="options">What is logged.</param>
    /// <returns>A session.</returns>
    public static ISession CreateSession(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        IReadOnlyList<ISessionValues> values,
        SqliteOptions options
    )
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(options);

        return ConfiguredSession.Over(
            settings => AdoptedSession(connection, transaction, settings),
            Dialect,
            options,
            values
        );
    }

    private static SqliteSession AdoptedSession(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        IReadOnlyList<SessionSetting> settings
    )
    {
        if (settings.Count > 0 && transaction is null)
        {
            throw new ArgumentException(
                "A session with values needs a transaction, as on PostgreSQL, where the application sets them in it.",
                nameof(transaction)
            );
        }

        var callers = CallersConnection.Adopt(connection, transaction);

        return new SqliteSession(connection, callers);
    }

    /// <summary>Creates a session factory over a SQLite data source.</summary>
    /// <param name="connectionString">The SQLite connection string (e.g. <c>Data Source=app.db</c>).</param>
    /// <returns>A session factory.</returns>
    public static ISessionFactory CreateSessionFactory(string connectionString) =>
        new SessionFactory(CreateDataSource(connectionString));

    /// <summary>Creates a session factory with options, as for logging the SQL or registering functions.</summary>
    /// <param name="connectionString">The SQLite connection string.</param>
    /// <param name="options">The options.</param>
    /// <returns>A session factory.</returns>
    public static ISessionFactory CreateSessionFactory(
        string connectionString,
        SqliteOptions options
    ) => new SessionFactory(CreateDataSource(connectionString, options));

    /// <summary>
    /// Creates a data source with options. Given to <see cref="EnsureCreatedAsync(IDataSource, CancellationToken)"/>, its
    /// statements are logged too.
    /// </summary>
    /// <param name="connectionString">The SQLite connection string.</param>
    /// <param name="options">The options.</param>
    /// <returns>An open-able data source.</returns>
    public static IDataSource CreateDataSource(string connectionString, SqliteOptions options) =>
        ConfiguredDataSource.Over(
            () => new SqliteDataSource(connectionString, options.ConfigureConnection),
            Dialect,
            options
        );

    /// <summary>Creates a SQLite <see cref="IDataSource"/> (keeps a shared in-memory database alive for its lifetime).</summary>
    /// <param name="connectionString">The SQLite connection string.</param>
    /// <returns>An open-able data source.</returns>
    public static IDataSource CreateDataSource(string connectionString) =>
        new SqliteDataSource(connectionString);

    /// <summary>The SQLite SQL dialect (identifiers, named placeholders, capabilities).</summary>
    public static ISqlDialect Dialect => SqliteDialect.Instance;

    /// <summary>Applies the generated initial schema to a file/disk database. Idempotent.</summary>
    /// <param name="connectionString">The SQLite connection string (file/disk).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the schema has been applied.</returns>
    /// <remarks>For a shared in-memory database, use <see cref="EnsureCreatedAsync(IDataSource, CancellationToken)"/>
    /// with the same kept-alive data source the sessions are opened from, so the schema persists.</remarks>
    public static async ValueTask EnsureCreatedAsync(
        string connectionString,
        CancellationToken cancellationToken = default
    )
    {
        await using var dataSource = CreateDataSource(connectionString);
        await EnsureCreatedAsync(dataSource, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Applies the generated initial schema using an existing (kept-alive) data source. Idempotent.</summary>
    /// <param name="dataSource">The data source the sessions will also be opened from.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the schema has been applied.</returns>
    public static async ValueTask EnsureCreatedAsync(
        IDataSource dataSource,
        CancellationToken cancellationToken = default
    )
    {
        await using var db = await dataSource.OpenAsync(cancellationToken).ConfigureAwait(false);
        await SchemaInitializer.EnsureCreatedAsync(db, cancellationToken).ConfigureAwait(false);
    }
}
