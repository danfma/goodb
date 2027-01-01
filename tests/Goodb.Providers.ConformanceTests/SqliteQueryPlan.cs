using Microsoft.Data.Sqlite;

namespace Goodb.Providers.ConformanceTests;

/// <summary>How SQLite reads the rows of a statement that calls <c>datetime</c> (109).</summary>
internal static class SqliteQueryPlan
{
    // A connection of its own has none of the functions of the provider, which a plan only looks for.
    public static async Task<string> OfAsync(string connectionString, string sql)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();

        connection.CreateFunction(
            "goodb_instant",
            static (string? day, string? _, string? _) => day,
            isDeterministic: true
        );

        await using var command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + sql;
        await using var reader = await command.ExecuteReaderAsync();
        var plan = new List<string>();

        while (await reader.ReadAsync())
        {
            plan.Add(reader.GetString(3));
        }

        return string.Join('\n', plan);
    }
}
