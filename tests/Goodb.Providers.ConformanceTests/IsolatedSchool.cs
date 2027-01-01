using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A PostgreSQL database with the policed tables of <c>isolation.goql</c>, reached as a role of its own, which the
/// policies hold, through a pool of one connection: what one session leaves on it, the next one finds.
/// </summary>
internal sealed class IsolatedSchool : IAsyncDisposable
{
    public static readonly Guid North = new("11111111-1111-1111-1111-111111111111");

    public static readonly Guid South = new("22222222-2222-2222-2222-222222222222");

    private readonly ProviderHarness _owner;

    private IsolatedSchool(ProviderHarness owner, string applicationConnection, IDataSource source)
    {
        _owner = owner;
        ApplicationConnection = applicationConnection;
        Source = source;
        Sessions = new SessionFactory(source);
    }

    /// <summary>The connection of the role that the policies hold.</summary>
    public string ApplicationConnection { get; }

    public IDataSource Source { get; }

    public ISessionFactory Sessions { get; }

    /// <summary>The connection of the owner of the tables, which no policy holds.</summary>
    public string OwnerConnection => _owner.ConnectionString;

    public static async Task<IsolatedSchool> CreateAsync(PostgreSqlOptions? options = null)
    {
        var owner = await ProviderHarness.CreateAsync("postgres");
        var role = $"iso_{Guid.NewGuid():N}";

        await owner.ExecuteAsync(
            $"""
            CREATE ROLE {role} LOGIN PASSWORD 'isolated' NOSUPERUSER NOBYPASSRLS;
            GRANT USAGE ON SCHEMA isolation TO {role};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA isolation TO {role};
            GRANT USAGE ON SCHEMA larder TO {role};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA larder TO {role};
            GRANT USAGE ON SCHEMA vacancy TO {role};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA vacancy TO {role};
            GRANT USAGE ON SCHEMA stalls TO {role};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA stalls TO {role};
            """
        );

        var connection = new NpgsqlConnectionStringBuilder(owner.ConnectionString)
        {
            Username = role,
            Password = "isolated",
            MaxPoolSize = 1,
            // As behind a pooler that resets nothing: a value left on the connection would be seen.
            NoResetOnClose = true,
            Timeout = 10,
        }.ConnectionString;

        return new IsolatedSchool(
            owner,
            connection,
            GoodbPostgres.CreateDataSource(connection, options ?? new PostgreSqlOptions())
        );
    }

    public static IsolationSessionValues ValuesOf(Guid tenant, int clearance = 1) =>
        new() { TenantId = tenant, Clearance = clearance };

    public ValueTask<ISession> OpenAsync(Guid tenant, int clearance = 1) =>
        Sessions.OpenSessionAsync(ValuesOf(tenant, clearance));

    /// <summary>A lesson, a pupil and a mark for each tenant, the ids of the south from 101.</summary>
    public async Task SeedAsync()
    {
        foreach (var (tenant, first) in new[] { (North, 1), (South, 101) })
        {
            await using var session = await OpenAsync(tenant, clearance: 3);
            await session.IsolatedAddLesson(first, $"lesson {first}");
            await session.IsolatedAddPupil(first, $"pupil {first}", first * 10);
            await session.IsolatedAddMark(first, pupil: first, lesson: first, grade: 8);
            await session.IsolatedAddSecret(first, level: 1, text: "open");
            await session.IsolatedAddSecret(first + 1, level: 3, text: "closed");
        }
    }

    public Task ExecuteAsOwnerAsync(string sql) => _owner.ExecuteAsync(sql);

    public Task<IReadOnlyList<string>> RowsAsOwnerAsync(string sql) => _owner.RowsAsync(sql);

    /// <summary>
    /// What the connection of the pool holds now for a session without values: the setting of the tenant and the
    /// process that serves it.
    /// </summary>
    public async Task<(string Tenant, int Backend)> LeftOnConnectionAsync()
    {
        await using var db = await Source.OpenAsync();

        var rows = db.QueryAsync(
            new AdmittedStatement(
                new SqlStatement(
                    "SELECT coalesce(current_setting('isolation.tenant_id', true), ''), pg_backend_pid()"
                )
            ),
            static reader => (reader.GetValue<string>(0), reader.GetValue<int>(1))
        );

        await foreach (var row in rows)
        {
            return row;
        }

        throw new InvalidOperationException("The query returned no row.");
    }

    /// <summary>
    /// The plan of the statement that the unit sends, with the values of its parameters, for the role of
    /// <paramref name="connectionString"/> and the tenant of the north.
    /// </summary>
    public async Task<string> PlanAsync(
        string connectionString,
        Func<ISession, Task> unit,
        params object[] values
    )
    {
        using var log = new RecordedLog();

        await using var sessions = GoodbPostgres.CreateSessionFactory(
            ApplicationConnection,
            log.ForPostgreSql()
        );

        await using (var session = await sessions.OpenSessionAsync(ValuesOf(North)))
        {
            await unit(session);
        }

        var sql = log.Entries.Last(x => x.Properties.ContainsKey("Sql")).Sql;

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        await using (var settings = connection.CreateCommand())
        {
            settings.CommandText =
                $"SELECT set_config('{TenantApplication.Tenant}', '{North}', false), set_config('enable_seqscan', 'off', false)";

            await settings.ExecuteNonQueryAsync();
        }

        await using var command = connection.CreateCommand();
        command.CommandText = "EXPLAIN (COSTS OFF) " + sql;

        foreach (var value in values)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        }

        await using var reader = await command.ExecuteReaderAsync();
        var lines = new List<string>();

        while (await reader.ReadAsync())
        {
            lines.Add(reader.GetString(0));
        }

        return string.Join('\n', lines);
    }

    public async ValueTask DisposeAsync()
    {
        await Sessions.DisposeAsync();
        await _owner.DisposeAsync();
    }
}
