using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Provider.PostgreSql;
using Goodb.Testing.PostgreSql;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A database of its own with three who connect to it: the superuser, the owner of the database, and a role without any
/// right to create.
/// </summary>
internal sealed class ExtensionDatabase : IAsyncDisposable
{
    private const string Password = "secret";

    private readonly PostgresDatabase _database;
    private readonly List<IDataSource> _sources = [];

    private ExtensionDatabase(PostgresDatabase database, string suffix)
    {
        _database = database;
        OwnerRole = "owner_" + suffix;
        PlainRole = "plain_" + suffix;
        Superuser = Source(database.ConnectionString);
        Owner = Source(As(OwnerRole));
        Plain = Source(As(PlainRole));
    }

    public string OwnerRole { get; }

    public string PlainRole { get; }

    public IDataSource Superuser { get; }

    public IDataSource Owner { get; }

    public IDataSource Plain { get; }

    public static async Task<ExtensionDatabase> CreateAsync()
    {
        var database = await PostgresDatabase.CreateAsync();
        var created = new ExtensionDatabase(database, Guid.NewGuid().ToString("N")[..12]);
        var name = new NpgsqlConnectionStringBuilder(database.ConnectionString).Database;

        await created.ExecuteAsync(
            $"CREATE ROLE {created.OwnerRole} LOGIN PASSWORD '{Password}';"
                + $"CREATE ROLE {created.PlainRole} LOGIN PASSWORD '{Password}';"
                + $"ALTER DATABASE {name} OWNER TO {created.OwnerRole};"
        );

        // The tests of column types give every database 'citext' (044); these start without any extension.
        await created.ExecuteAsync("DROP EXTENSION citext");

        return created;
    }

    public static Task<ApplyReport> ApplyAsync(IDataSource who, params string[] migrations) =>
        ApplyAsync(who, allowDestructive: false, migrations);

    public static async Task<ApplyReport> ApplyAsync(
        IDataSource who,
        bool allowDestructive,
        params string[] migrations
    ) =>
        await new MigrationApplier(who, AppliedDatabase.ToolVersion).ApplyAsync(
            LanguageMigrations.Directory(migrations),
            allowDestructive
        );

    /// <summary>Gives the role without rights what it needs to write the history, which has to be there.</summary>
    public Task GrantHistoryAsync() =>
        ExecuteAsync(
            $"GRANT USAGE ON SCHEMA goodb TO {PlainRole};"
                + $"GRANT SELECT, INSERT, UPDATE ON goodb.migration_history TO {PlainRole};"
        );

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_database.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Each extension but that of PL/pgSQL, as <c>name in schema</c>.</summary>
    public async Task<List<string>> ExtensionsAsync() =>
        await RowsAsync(
            "SELECT e.extname || ' in ' || n.nspname FROM pg_extension e "
                + "JOIN pg_namespace n ON n.oid = e.extnamespace WHERE e.extname <> 'plpgsql' ORDER BY 1"
        );

    public async Task<List<string>> RowsAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_database.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();

        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    public Task<string> RunWithPsqlAsync(string script) =>
        _database.RunWithPsqlAsync(script, stopsAtAnError: true);

    public async ValueTask DisposeAsync()
    {
        foreach (var source in _sources)
        {
            await source.DisposeAsync();
        }

        await _database.DisposeAsync();
    }

    private string As(string role) =>
        new NpgsqlConnectionStringBuilder(_database.ConnectionString)
        {
            Username = role,
            Password = Password,
        }.ConnectionString;

    private IDataSource Source(string connectionString)
    {
        var source = GoodbPostgres.CreateDataSource(connectionString);
        _sources.Add(source);

        return source;
    }
}
