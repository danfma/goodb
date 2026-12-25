using Goodb.Abstractions.Querying;
using Goodb.Migrations.FunctionalTests.Infra;

namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>A database of its own in the shared container, so that its migration history is not another test's.</summary>
public static class ToolDatabase
{
    public static async Task<string> CreateAsync()
    {
        var name = "tool_" + Guid.NewGuid().ToString("N");
        var server = await PostgresFixture.ConnectionStringAsync();
        await PostgresFixture.CreateDatabaseAsync(name);

        // The last value of a key wins.
        return $"{server};Database={name}";
    }

    public static async Task<IReadOnlyList<string>> ColumnsAsync(
        string connectionString,
        string schema
    )
    {
        await using var dataSource = Goodb.Provider.PostgreSql.GoodbPostgres.CreateDataSource(
            connectionString
        );

        await using var db = await dataSource.OpenAsync();
        await db.BeginAsync();

        var sql =
            "SELECT table_name || '.' || column_name FROM information_schema.columns "
            + $"WHERE table_schema = '{schema}' ORDER BY 1";

        var columns = new List<string>();

        await foreach (
            var column in db.QueryAsync(
                new PreparedStatement(sql),
                static r => r.GetValue<string>(0)
            )
        )
        {
            columns.Add(column);
        }

        await db.CommitAsync();

        return columns;
    }
}
