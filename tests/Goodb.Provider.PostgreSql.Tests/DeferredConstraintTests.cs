using Goodb.Provider.PostgreSql.Tests.Schema.Catalog;
using Npgsql;
using Testcontainers.PostgreSql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Provider.PostgreSql.Tests;

/// <summary>
/// A unit that commits on its own (017) can fail at the commit, after its RETURNING row was already sent. That
/// failure must reach the caller: a returned row means the write is durable.
/// </summary>
public sealed class DeferredConstraintTests
{
    [Test]
    public async Task Failure_at_the_implicit_commit_reaches_the_caller()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:16-alpine").Build();
        await postgres.StartAsync();
        var connectionString = postgres.GetConnectionString();
        await GoodbPostgres.EnsureCreatedAsync(connectionString);
        await using var admin = NpgsqlDataSource.Create(connectionString);

        await using (
            var command = admin.CreateCommand(
                """
                CREATE FUNCTION refuse() RETURNS trigger LANGUAGE plpgsql AS
                $$ BEGIN RAISE EXCEPTION 'refused at commit'; END $$;
                CREATE CONSTRAINT TRIGGER refuse_widget AFTER INSERT ON catalog.widget
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION refuse();
                """
            )
        )
        {
            await command.ExecuteNonQueryAsync();
        }

        await using var factory = GoodbPostgres.CreateSessionFactory(connectionString);
        await using var session = await factory.OpenSessionAsync();

        await Assert
            .That(async () => await session.CreateWidget(Guid.NewGuid(), "refused", 1))
            .Throws<PostgresException>();
    }
}
