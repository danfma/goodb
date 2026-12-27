using System.Data;
using Goodb.Abstractions.Providers;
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

    // Without arrays the driver would refuse the first collection, far from where the data source was built.
    [Test]
    public async Task One_built_without_arrays_is_refused_at_every_session_with_the_line_to_add()
    {
        await using var database = await PostgresDatabase.CreateAsync();

        // One connection: a refused session that kept it would leave none for the next.
        await using var own = new NpgsqlSlimDataSourceBuilder(
            $"{database.ConnectionString};Maximum Pool Size=1;Timeout=5"
        ).Build();

        await using var factory = GoodbPostgres.CreateSessionFactory(own);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var refused = await Assert
                .That(async () => await factory.OpenSessionAsync())
                .Throws<InvalidOperationException>();

            await Assert.That(refused!.Message).Contains("builder.EnableArrays();");
        }

        await using var dataSource = GoodbPostgres.CreateDataSource(own);

        await Assert
            .That(async () => await GoodbPostgres.EnsureCreatedAsync(dataSource))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task One_built_with_arrays_is_asked_without_a_statement_being_sent()
    {
        await using var database = await PostgresDatabase.CreateAsync();
        var name = $"arrays-{Guid.NewGuid():N}";

        var builder = new NpgsqlSlimDataSourceBuilder(
            $"{database.ConnectionString};Application Name={name};Maximum Pool Size=1"
        );

        builder.EnableArrays();
        await using var own = builder.Build();
        await using var dataSource = GoodbPostgres.CreateDataSource(own);

        await using (await dataSource.OpenAsync())
        {
            await using var observer = new NpgsqlConnection(database.ConnectionString);
            await observer.OpenAsync();

            await using var last = new NpgsqlCommand(
                "SELECT query FROM pg_stat_activity WHERE application_name = $1",
                observer
            );

            last.Parameters.AddWithValue(name);

            // What the driver itself asks when it connects stays the last statement of the connection.
            await Assert.That((string?)await last.ExecuteScalarAsync()).DoesNotContain("$1");
        }

        // The connection that was asked serves what follows.
        await GoodbPostgres.EnsureCreatedAsync(dataSource);
        await using var factory = GoodbPostgres.CreateSessionFactory(own);
        await using var session = await factory.OpenSessionAsync();
        await session.CreateStockItem(Guid.NewGuid(), "bolt");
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
            .That(async () => await session.ExecuteAsync(new AdmittedStatement(slow)))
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
