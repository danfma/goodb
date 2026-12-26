using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Migrations;
using Goodb.Provider.Sqlite;
using Microsoft.Data.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A first migration of the generated snapshot has the constraints that schema creation gives.</summary>
public sealed class SchemaMigrationConformanceTests
{
    private const string PostgresConstraints =
        "SELECT conrelid::regclass::text || ' ' || conname || ' ' || pg_get_constraintdef(oid) "
        + "FROM pg_constraint WHERE contype IN ('c', 'u', 'p') AND conrelid <> 0 "
        + "AND conrelid::regclass::text <> 'goodb_migration_history' "
        + "AND conrelid::regclass::text NOT LIKE 'isolation.%' ORDER BY 1";

    private const string SqliteTables =
        "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = 'contacts.contact'";

    [Test]
    public async Task Postgres_gets_the_constraints_of_schema_creation()
    {
        await using var created = await ProviderHarness.CreateAsync("postgres");
        await using var migrated = await MigratedDatabase.CreateAsync();
        migrated.Capture(ArtifactSchema.Current);

        var result = await migrated.ApplyAsync();

        await Assert.That(result.Refusal).IsNull();
        var expected = await Constraints(created.ConnectionString);
        await Assert.That(expected.Any(x => x.Contains("phone_digits"))).IsTrue();
        await Assert.That(await migrated.QueryAsync(PostgresConstraints)).IsEquivalentTo(expected);

        await Assert
            .That(async () =>
                await migrated.QueryAsync(
                    "INSERT INTO contacts.contact VALUES (1, 'b', NULL, 1) RETURNING mail"
                )
            )
            .Throws<PostgresException>();
    }

    [Test]
    public async Task Sqlite_gets_the_table_of_schema_creation()
    {
        var connectionString = $"Data Source=mig_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        var script = MigrationRunner.DryRun(FirstMigration(), DialectId.Sqlite);

        await using var dataSource = GoodbSqlite.CreateDataSource(connectionString);
        await GoodbSqlite.EnsureCreatedAsync(dataSource);

        await using var created = new SqliteConnection(connectionString);
        await created.OpenAsync();
        await using var migrated = new SqliteConnection("Data Source=:memory:");
        await migrated.OpenAsync();
        migrated.CreateCollation("goodb_decimal", string.CompareOrdinal);
        migrated.CreateFunction("goodb_single", (long? x) => (double?)(float?)x, true);
        await Execute(migrated, script);

        var expected = await Rows(created, SqliteTables);
        await Assert.That(expected).IsNotEmpty();
        await Assert.That(await Rows(migrated, SqliteTables)).IsEquivalentTo(expected);
    }

    private static Migration FirstMigration()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "goodb_dry_" + Guid.NewGuid().ToString("N")
        );

        try
        {
            return MigrationRunner.Create(ArtifactSchema.Current, directory, "init").Migration!;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task Execute(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<List<string>> Rows(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();

        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    private static async Task<List<string>> Constraints(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = PostgresConstraints;
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();

        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }
}
