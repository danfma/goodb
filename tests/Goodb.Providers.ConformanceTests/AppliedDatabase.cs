using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Changes;
using Goodb.Provider.PostgreSql;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.Testing.PostgreSql;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>An empty PostgreSQL database that prepared migrations are applied to.</summary>
internal sealed class AppliedDatabase : IAsyncDisposable
{
    public const string ToolVersion = "1.2.3";

    private const string Schema =
        "module app; entity Item { id: Int @primary; a: Int?; } entity Owner { id: Int @primary; }";

    private readonly PostgresDatabase _database;

    private AppliedDatabase(PostgresDatabase database, IDataSource dataSource)
    {
        _database = database;
        DataSource = dataSource;
    }

    public IDataSource DataSource { get; }

    public string ConnectionString => _database.ConnectionString;

    public static TableRef Item => LoweredSchema.Of(Schema).Table("Item");

    public static async Task<AppliedDatabase> CreateAsync()
    {
        var database = await PostgresDatabase.CreateAsync();

        return new AppliedDatabase(
            database,
            GoodbPostgres.CreateDataSource(database.ConnectionString)
        );
    }

    /// <summary>A migration of these changes; the statement of each is on a line of its own.</summary>
    public static PreparedMigration Migration(
        int number,
        string name,
        params DatabaseChange[] changes
    ) => Prepared(number, name, name, withoutTransaction: false, changes);

    public static PreparedMigration Prepared(
        int number,
        string name,
        string content,
        bool withoutTransaction,
        params DatabaseChange[] changes
    )
    {
        var label = $"{number:D4}_{name}";

        return PreparedMigration.From(
            MigrationFileName.From(label + MigrationFileName.Extension)!.Value,
            MigrationHash.Of(content),
            [
                .. changes.Select(
                    (x, i) => new SourcedChange(x, StatementSource.From($"{label}.goml({i + 2})"))
                ),
            ],
            PostgreSqlChangeWriter.Instance,
            withoutTransaction
        );
    }

    public static RunSql Sql(string body) => new(SqlDialects.PostgreSql, body);

    /// <summary>The first migration of most tests: the schema <c>app</c> with two tables.</summary>
    public static PreparedMigration Initial()
    {
        var schema = LoweredSchema.Of(Schema);

        return Migration(
            1,
            "create",
            new CreateSchema("app"),
            new CreateTable(schema.Entity("Item")),
            new CreateTable(schema.Entity("Owner"))
        );
    }

    public Task<ApplyReport> ApplyAsync(params PreparedMigration[] migrations) =>
        ApplyAsync(allowDestructive: false, CancellationToken.None, migrations);

    public async Task<ApplyReport> ApplyAsync(
        bool allowDestructive,
        CancellationToken cancellationToken,
        params PreparedMigration[] migrations
    ) =>
        await new MigrationApplier(
            PostgreSqlMigrationDatabase.Instance,
            DataSource,
            ToolVersion
        ).ApplyAsync(
            HandMadeMigrations.Of(migrations),
            allowDestructive,
            cancellationToken: cancellationToken
        );

    public Task<string> RunWithPsqlAsync(
        string script,
        string? role = null,
        bool stopsAtAnError = false
    ) => _database.RunWithPsqlAsync(script, role, stopsAtAnError);

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Each row as its values, joined by <c>|</c>.</summary>
    public async Task<List<string>> RowsAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();

        while (await reader.ReadAsync())
        {
            rows.Add(
                string.Join(
                    '|',
                    Enumerable
                        .Range(0, reader.FieldCount)
                        .Select(x =>
                            Convert.ToString(
                                reader.GetValue(x),
                                System.Globalization.CultureInfo.InvariantCulture
                            )
                        )
                )
            );
        }

        return rows;
    }

    public Task<List<string>> RecordedAsync() =>
        RowsAsync("SELECT name, position, how FROM goodb.migration_history ORDER BY position");

    public async Task WaitUntilAsync(string countIsNotZero)
    {
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        while ((await RowsAsync(countIsNotZero))[0] == "0")
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), patience.Token);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DataSource.DisposeAsync();
        await _database.DisposeAsync();
    }
}
