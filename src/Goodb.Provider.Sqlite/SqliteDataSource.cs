using System;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Sessions;
using Microsoft.Data.Sqlite;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// Opens SQLite <see cref="IDbSession"/> instances over fresh connections (spec 005 FR-002). For a
/// shared in-memory database (<c>Mode=Memory;Cache=Shared</c>) it holds one keep-alive connection open for
/// its lifetime, so the database persists across the sessions it hands out (an in-memory DB is dropped when
/// its last connection closes — 005 D12). File and server-less disk databases need no keep-alive.
/// </summary>
internal sealed class SqliteDataSource : IDataSource
{
    private readonly string _connectionString;
    private readonly SqliteConnection? _keepAlive;

    public SqliteDataSource(string connectionString)
    {
        _connectionString = WithForeignKeys(connectionString);

        if (IsInMemory(connectionString))
        {
            _keepAlive = new SqliteConnection(_connectionString);
            _keepAlive.Open();
        }
    }

    public async ValueTask<IDbSession> OpenAsync(CancellationToken cancellationToken = default)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        DecimalCollation.Register(connection);
        DecimalFunctions.Register(connection);
        DecimalAggregates.Register(connection);
        SinglePrecision.Register(connection);
        IntRange.Register(connection);
        ValueCollectionFunctions.Register(connection);

        return new SqliteSession(connection);
    }

    // SQLite has no settings: a unit binds the values that it reads, and a policy is not held here.
    public ValueTask<IDbSession> OpenAsync(
        IReadOnlyList<SessionSetting> settings,
        CancellationToken cancellationToken = default
    ) => OpenAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        if (_keepAlive is not null)
        {
            await _keepAlive.DisposeAsync().ConfigureAwait(false);
        }
    }

    // The driver then turns them on each time it opens a connection, a pooled one included, rather than leaving
    // the default of the SQLite build in place.
    private static string WithForeignKeys(string connectionString)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);

        if (builder.ForeignKeys == false)
        {
            throw new ArgumentException(
                "Goodb enforces foreign keys: remove 'Foreign Keys=False' from the connection string.",
                nameof(connectionString)
            );
        }

        builder.ForeignKeys = true;

        return builder.ToString();
    }

    private static bool IsInMemory(string connectionString) =>
        connectionString.Contains("Memory", StringComparison.OrdinalIgnoreCase)
        || connectionString.Contains(":memory:", StringComparison.OrdinalIgnoreCase);
}
