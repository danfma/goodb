using Npgsql;
using Testcontainers.PostgreSql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>The column names that the generator refuses (ORM116), against the database that keeps them.</summary>
public sealed class SystemColumnConformanceTests
{
    [Test]
    public async Task PostgreSQL_refuses_a_table_with_a_column_named_like_a_system_column()
    {
        await using var container = new PostgreSqlBuilder("postgres:16-alpine").Build();
        await container.StartAsync();
        await using var connection = new NpgsqlConnection(container.GetConnectionString());
        await connection.OpenAsync();

        foreach (var column in new[] { "ctid", "xmin", "xmax", "cmin", "cmax", "tableoid" })
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"CREATE TABLE refused (\"{column}\" integer)";

            var refusal = await Assert
                .That(async () => await command.ExecuteNonQueryAsync())
                .Throws<PostgresException>();

            await Assert.That(refusal!.SqlState).IsEqualTo("42701").Because(column);
        }

        // The names are case-sensitive where quoted, as the generated DDL quotes them.
        await using var accepted = connection.CreateCommand();
        accepted.CommandText = "CREATE TABLE accepted (\"Xmin\" integer, \"oid\" integer)";
        await accepted.ExecuteNonQueryAsync();
    }
}
