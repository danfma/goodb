using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Outbox;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A PostgreSQL database with the tables of <c>outbox.goql</c> and a message of each tenant, and login roles of its
/// own, each through a pool of one connection.
/// </summary>
internal sealed class OutboxDatabase : IAsyncDisposable
{
    public static readonly Guid North = new("11111111-1111-1111-1111-111111111111");

    public static readonly Guid South = new("22222222-2222-2222-2222-222222222222");

    private readonly ProviderHarness _owner;

    private readonly List<IAsyncDisposable> _opened = [];

    private OutboxDatabase(ProviderHarness owner) => _owner = owner;

    public string OwnerConnection => _owner.ConnectionString;

    public static async Task<OutboxDatabase> CreateAsync()
    {
        var owner = await ProviderHarness.CreateAsync("postgres");
        var database = new OutboxDatabase(owner);

        await owner.ExecuteAsync(
            $"""
            INSERT INTO outbox.message (id, tenant_id, body, sent)
            VALUES (1, '{North}', 'north', false), (101, '{South}', 'south', false);
            INSERT INTO outbox.event (id, tenant_id, kind)
            VALUES (1, '{North}', 1), (2, '{North}', 2), (101, '{South}', 1), (102, '{South}', 2);
            INSERT INTO outbox.tenant (id, name) VALUES ('{North}', 'north'), ('{South}', 'south');
            INSERT INTO outbox.job (id, tenant_id) VALUES (1, '{North}'), (101, '{South}');
            -- For what runs as the role itself, after 'SET ROLE'.
            GRANT USAGE ON SCHEMA outbox TO outbox_dispatcher;
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA outbox TO outbox_dispatcher;
            """
        );

        return database;
    }

    public static OutboxSessionValues ValuesOf(Guid tenant, Guid? auditTenant = null) =>
        new() { TenantId = tenant, AuditTenant = auditTenant ?? tenant };

    /// <summary>A login role, with what a clause of <c>GRANT</c> gives it of the role of a policy.</summary>
    public async Task<string> RoleAsync(
        string? grantedRole = null,
        string withInherit = "TRUE",
        int maxPoolSize = 4
    )
    {
        var role = $"out_{Guid.NewGuid():N}";

        await _owner.ExecuteAsync(
            $"""
            CREATE ROLE {role} LOGIN PASSWORD 'outbox' NOSUPERUSER NOBYPASSRLS;
            GRANT USAGE ON SCHEMA outbox TO {role};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA outbox TO {role};
            """
        );

        if (grantedRole is not null)
        {
            await _owner.ExecuteAsync(
                $"GRANT {grantedRole} TO {role} WITH INHERIT {withInherit}, SET TRUE"
            );
        }

        return new NpgsqlConnectionStringBuilder(OwnerConnection)
        {
            Username = role,
            Password = "outbox",
            // One connection for the tests that change what it is; the others open two sessions at once.
            MaxPoolSize = maxPoolSize,
            NoResetOnClose = true,
            Timeout = 10,
        }.ConnectionString;
    }

    public ISessionFactory Factory(string connection, PostgreSqlOptions? options = null)
    {
        var factory = new SessionFactory(
            GoodbPostgres.CreateDataSource(connection, options ?? new PostgreSqlOptions())
        );

        _opened.Add(factory);

        return factory;
    }

    public Task ExecuteAsOwnerAsync(string sql) => _owner.ExecuteAsync(sql);

    public Task<IReadOnlyList<string>> RowsAsOwnerAsync(string sql) => _owner.RowsAsync(sql);

    public async ValueTask DisposeAsync()
    {
        foreach (var opened in _opened)
        {
            await opened.DisposeAsync();
        }

        await _owner.DisposeAsync();
    }
}
