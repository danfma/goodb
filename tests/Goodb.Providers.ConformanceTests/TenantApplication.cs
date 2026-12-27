using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// The application that isolates its tenants already (067): a PostgreSQL connection and a transaction of its own, in
/// which it sets the values that its policies read.
/// </summary>
internal sealed class TenantApplication : IAsyncDisposable
{
    public const string Tenant = "isolation.tenant_id";

    public const string Clearance = "isolation.clearance";

    private TenantApplication(NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        Connection = connection;
        Transaction = transaction;
    }

    public NpgsqlConnection Connection { get; }

    public NpgsqlTransaction Transaction { get; }

    public static async Task<TenantApplication> BeginAsync(string connectionString)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        return new TenantApplication(connection, await connection.BeginTransactionAsync());
    }

    /// <summary>A transaction in which the application set both values of <c>isolation</c>.</summary>
    public static async Task<TenantApplication> BeginAsync(
        string connectionString,
        Guid tenant,
        int clearance = 1
    )
    {
        var application = await BeginAsync(connectionString);
        await application.SetAsync(Tenant, tenant.ToString());
        await application.SetAsync(Clearance, $"{clearance}");

        return application;
    }

    public ISession Session(Guid tenant, int clearance = 1, PostgreSqlOptions? options = null) =>
        GoodbPostgres.CreateSession(
            Connection,
            Transaction,
            IsolatedSchool.ValuesOf(tenant, clearance),
            options ?? new PostgreSqlOptions()
        );

    public async Task SetAsync(string setting, string value, bool isLocal = true)
    {
        await using var command = new NpgsqlCommand(
            "SELECT set_config($1, $2, $3)",
            Connection,
            Transaction
        );

        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = setting });
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = value });
        command.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = isLocal });
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>What the setting holds now, or null when it was never set.</summary>
    public async Task<string?> SettingAsync(string setting)
    {
        await using var command = new NpgsqlCommand(
            "SELECT current_setting($1, true)",
            Connection,
            Transaction
        );

        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = setting });

        return await command.ExecuteScalarAsync() as string;
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var command = new NpgsqlCommand(sql, Connection, Transaction);
        await command.ExecuteNonQueryAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await Transaction.DisposeAsync();
        await Connection.DisposeAsync();
    }
}
