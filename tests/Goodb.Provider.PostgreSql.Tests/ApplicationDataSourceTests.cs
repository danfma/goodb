using System.Data;
using Goodb.Abstractions.Querying;
using Goodb.Provider.PostgreSql.Tests.Schema.Catalog;
using Goodb.Testing.PostgreSql;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Provider.PostgreSql.Tests;

/// <summary>Sessions over a data source of the driver that the application configured, and keeps.</summary>
public sealed class ApplicationDataSourceTests
{
    [Test]
    public async Task It_creates_the_schema_and_serves_the_sessions_and_is_not_disposed()
    {
        await using var database = await PostgresDatabase.CreateAsync();
        await using var own = new NpgsqlDataSourceBuilder(database.ConnectionString).Build();
        var id = Guid.NewGuid();

        await using (var dataSource = GoodbPostgres.CreateDataSource(own))
        {
            await GoodbPostgres.EnsureCreatedAsync(dataSource);
        }

        await using (var factory = GoodbPostgres.CreateSessionFactory(own))
        {
            await using var session = await factory.OpenSessionAsync();
            await session.CreateStockItem(id, "bolt");
        }

        await using var connection = await own.OpenConnectionAsync();
        await Assert.That(connection.State).IsEqualTo(ConnectionState.Open);
    }

    // The limit is read from the text that the driver gives back, not from the one that the application wrote.
    [Test]
    public async Task Its_time_limit_holds_for_what_may_take_long()
    {
        await using var database = await PostgresDatabase.CreateAsync();

        await using var own = new NpgsqlDataSourceBuilder(
            $"{database.ConnectionString};Command Timeout=1"
        ).Build();

        await using var dataSource = GoodbPostgres.CreateDataSource(own);
        await using var session = await dataSource.OpenAsync();
        var slow = new PreparedStatement("SELECT pg_sleep(20)") { MayTakeLong = true };

        await Assert
            .That(async () => await session.ExecuteAsync(slow))
            .Throws<NpgsqlException>()
            .WithInnerException()
            .And.IsTypeOf<TimeoutException>();
    }

    [Test]
    public async Task A_time_limit_that_is_not_written_is_not_in_the_text_of_the_driver()
    {
        await using var own = new NpgsqlDataSourceBuilder("Host=localhost").Build();

        await Assert.That(own.ConnectionString).DoesNotContain("Timeout");
    }
}
