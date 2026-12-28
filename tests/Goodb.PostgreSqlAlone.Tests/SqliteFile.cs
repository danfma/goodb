using Goodb.Abstractions.Entities;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Provider.Sqlite;

namespace Goodb.PostgreSqlAlone.Tests;

/// <summary>A SQLite file of one test, deleted with it.</summary>
internal sealed class SqliteFile : IAsyncDisposable
{
    private readonly string _path;

    private SqliteFile(string path) => _path = path;

    public string ConnectionString => $"Data Source={_path};Pooling=False";

    /// <summary>The tables of one module, from its bindings: the whole schema is refused here.</summary>
    public async Task CreateTablesAsync(string module)
    {
        await using var source = GoodbSqlite.CreateDataSource(ConnectionString);
        await using var session = await source.OpenAsync();

        foreach (var binding in EntityBindings.All().Where(x => x.Schema == module))
        {
            await session.ExecuteAsync(
                new AdmittedStatement(
                    new PreparedStatement(binding.CreateTableSql(DialectId.Sqlite))
                )
            );
        }
    }

    public async Task<List<string>> TablesAsync()
    {
        await using var source = GoodbSqlite.CreateDataSource(ConnectionString);
        await using var session = await source.OpenAsync();
        var tables = new List<string>();

        var rows = session.QueryAsync(
            new AdmittedStatement(
                new PreparedStatement("SELECT name FROM sqlite_master WHERE type = 'table'")
            ),
            static reader => reader.GetValue<string>(0)
        );

        await foreach (var name in rows)
        {
            tables.Add(name);
        }

        return tables;
    }

    public ValueTask DisposeAsync()
    {
        File.Delete(_path);

        return ValueTask.CompletedTask;
    }

    public static SqliteFile Create() =>
        new(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".db"));
}
