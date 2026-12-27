using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Purge;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A PostgreSQL database with the tables of <c>purge.goql</c>, a folder and a note of each tenant, and login roles of
/// its own that are granted the roles of the policies.
/// </summary>
internal sealed class PurgeDatabase : IAsyncDisposable
{
    public static readonly Guid North = new("11111111-1111-1111-1111-111111111111");

    public static readonly Guid South = new("22222222-2222-2222-2222-222222222222");

    private readonly ProviderHarness _owner;

    private readonly List<IAsyncDisposable> _opened = [];

    private PurgeDatabase(ProviderHarness owner) => _owner = owner;

    public string OwnerConnection => _owner.ConnectionString;

    public static async Task<PurgeDatabase> CreateAsync()
    {
        var owner = await ProviderHarness.CreateAsync("postgres");
        var database = new PurgeDatabase(owner);

        await owner.ExecuteAsync(
            $"""
            INSERT INTO purge.folder (id, tenant_id, title) VALUES (1, '{North}', 'north'), (2, '{South}', 'south');
            INSERT INTO purge.note (id, tenant_id, folder_id, body)
            VALUES (1, '{North}', 1, 'north'), (101, '{South}', 2, 'south');
            -- For what runs as the role itself, after 'SET ROLE'.
            GRANT USAGE ON SCHEMA purge TO purge_janitor;
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA purge TO purge_janitor;
            """
        );

        return database;
    }

    public static PurgeSessionValues ValuesOf(Guid tenant) =>
        new() { TenantId = tenant, AuditTenant = tenant };

    /// <summary>A login role that is granted the given roles.</summary>
    public async Task<string> RoleAsync(IEnumerable<string> granted, string withInherit = "TRUE")
    {
        var role = $"prg_{Guid.NewGuid():N}";

        await _owner.ExecuteAsync(
            $"""
            CREATE ROLE {role} LOGIN PASSWORD 'purge' NOSUPERUSER NOBYPASSRLS;
            GRANT USAGE ON SCHEMA purge TO {role};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA purge TO {role};
            """
        );

        foreach (var other in granted)
        {
            await _owner.ExecuteAsync(
                $"GRANT {other} TO {role} WITH INHERIT {withInherit}, SET TRUE"
            );
        }

        return new NpgsqlConnectionStringBuilder(OwnerConnection)
        {
            Username = role,
            Password = "purge",
            MaxPoolSize = 1,
            NoResetOnClose = true,
            Timeout = 10,
        }.ConnectionString;
    }

    public ISessionFactory Factory(string connection)
    {
        var factory = new SessionFactory(GoodbPostgres.CreateDataSource(connection));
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
