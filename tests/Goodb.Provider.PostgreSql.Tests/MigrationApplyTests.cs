using Goodb.Provider.PostgreSql;
using Goodb.Provider.PostgreSql.Tests.Schema.Catalog;
using Goodb.Testing.PostgreSql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Provider.PostgreSql.Tests;

// US5 (T059): applying the generated initial schema creates the module schema + tables (schema-qualified,
// FR-020/FR-045), is idempotent (IF NOT EXISTS), and the resulting tables are immediately usable.
public sealed class MigrationApplyTests
{
    [Test]
    public async Task EnsureCreated_is_idempotent_and_creates_usable_schema()
    {
        await using var database = await PostgresDatabase.CreateAsync();
        var connectionString = database.ConnectionString;

        // Apply twice — second run must not fail (CREATE SCHEMA/TABLE IF NOT EXISTS).
        await GoodbPostgres.EnsureCreatedAsync(connectionString);
        await GoodbPostgres.EnsureCreatedAsync(connectionString);

        // The generated, schema-qualified table is immediately usable.
        await using var factory = GoodbPostgres.CreateSessionFactory(connectionString);
        var id = Guid.NewGuid();

        await using (var session = await factory.OpenSessionAsync())
        {
            await session.CreateWidget(id, "applied", 3);
        }

        await using (var session = await factory.OpenSessionAsync())
        {
            var widget = await session.GetAsync(new WidgetKey(id));
            await Assert.That(widget).IsNotNull();
            await Assert.That(widget!.Name).IsEqualTo("applied");
        }
    }
}
