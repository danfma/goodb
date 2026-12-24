using Goodb.Abstractions.Migrations;
using Goodb.Migrations;
using Goodb.Provider.PostgreSql;
using Npgsql;
using Testcontainers.PostgreSql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 024: the generated snapshot, applied as a migration, gives what schema creation gives.</summary>
public sealed class ForeignKeyMigrationConformanceTests
{
    private const string Constraints =
        "SELECT conrelid::regclass::text || ' ' || conname || ' ' || pg_get_constraintdef(oid) "
        + "FROM pg_constraint WHERE contype = 'f' ORDER BY 1";

    [Test]
    public async Task A_first_migration_creates_the_foreign_keys_of_schema_creation()
    {
        await using var created = await ProviderHarness.CreateAsync("postgres");
        await using var container = new PostgreSqlBuilder("postgres:16-alpine").Build();
        await container.StartAsync();
        var migrated = container.GetConnectionString();

        await Migrate(migrated);

        var expected = await ForeignKeys(created.ConnectionString);
        await Assert.That(expected).IsNotEmpty();
        await Assert.That(await ForeignKeys(migrated)).IsEquivalentTo(expected);
    }

    // The history is empty, so the first migration runs over tables that schema creation already made.
    [Test]
    public async Task A_first_migration_over_a_created_schema_keeps_its_foreign_keys()
    {
        await using var created = await ProviderHarness.CreateAsync("postgres");
        var expected = await ForeignKeys(created.ConnectionString);

        await Migrate(created.ConnectionString);

        await Assert.That(await ForeignKeys(created.ConnectionString)).IsEquivalentTo(expected);
    }

    private static async Task Migrate(string connectionString)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "goodb_fk_" + Guid.NewGuid().ToString("N")
        );

        try
        {
            MigrationRunner.Create(SchemaSnapshotRegistry.Current!, directory, "init");
            await using var dataSource = GoodbPostgres.CreateDataSource(connectionString);

            var result = await MigrationRunner.ApplyAsync(dataSource, directory);

            await Assert.That(result.Refusal).IsNull();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task<List<string>> ForeignKeys(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = Constraints;
        await using var reader = await command.ExecuteReaderAsync();
        var keys = new List<string>();

        while (await reader.ReadAsync())
        {
            keys.Add(reader.GetString(0));
        }

        return keys;
    }
}
