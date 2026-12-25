using Goodb.Abstractions.Querying;

namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>What the tool left in a database.</summary>
public static class ToolDatabase
{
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
