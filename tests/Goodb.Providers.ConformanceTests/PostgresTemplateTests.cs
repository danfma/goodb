using Goodb.Provider.PostgreSql;
using Goodb.Testing.PostgreSql;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>What the tests rely on when the database of each is a copy of one where the schema was created.</summary>
public sealed class PostgresTemplateTests
{
    // What DatabaseCatalog does not read, and a copy that lost it would let a test pass over.
    private const string Access = """
        SELECT 'table ' || c.oid::regclass || ' of ' || pg_get_userbyid(c.relowner) || ' to '
               || coalesce(c.relacl::text, '-') || ' rls ' || c.relrowsecurity || ' ' || c.relforcerowsecurity
          FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
         WHERE c.relkind IN ('r', 'p', 'v', 'S') AND n.nspname NOT IN ('pg_catalog', 'information_schema', 'pg_toast')
        UNION ALL
        SELECT 'policy ' || p.polname || ' on ' || p.polrelid::regclass || ' ' || p.polcmd::text || ' '
               || p.polpermissive || ' ' || p.polroles::regrole[]::text || ' '
               || coalesce(pg_get_expr(p.polqual, p.polrelid), '-') || ' '
               || coalesce(pg_get_expr(p.polwithcheck, p.polrelid), '-')
          FROM pg_policy p
        UNION ALL
        SELECT 'extension ' || extname || ' ' || extversion FROM pg_extension
        """;

    [Test]
    public async Task A_store_of_the_harness_has_the_catalog_of_EnsureCreated()
    {
        await using var created = await PostgresDatabase.CreateAsync();
        await GoodbPostgres.EnsureCreatedAsync(created.ConnectionString);
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        var expected = await CatalogAsync(created.ConnectionString);
        var actual = await CatalogAsync(harness.ConnectionString);

        foreach (var kind in new[] { "column ", "table ", "policy ", "extension citext" })
        {
            await Assert
                .That(expected.Any(x => x.StartsWith(kind, StringComparison.Ordinal)))
                .IsTrue();
        }

        await Assert.That(actual.Except(expected)).IsEmpty();
        await Assert.That(expected.Except(actual)).IsEmpty();
    }

    [Test]
    public async Task The_schema_is_created_once_and_no_copy_sees_the_rows_of_another()
    {
        var creations = 0;

        var template = new PostgresTemplate(async connectionString =>
        {
            Interlocked.Increment(ref creations);
            await ExecuteAsync(connectionString, "CREATE TABLE note (id int PRIMARY KEY)");
        });

        var copies = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => template.CopyAsync()));

        try
        {
            // The key would refuse the second row if two of them were one database.
            foreach (var copy in copies)
            {
                await ExecuteAsync(copy.ConnectionString, "INSERT INTO note VALUES (1)");
            }

            await Assert.That(creations).IsEqualTo(1);
        }
        finally
        {
            foreach (var copy in copies)
            {
                await copy.DisposeAsync();
            }
        }
    }

    [Test]
    public async Task A_template_that_a_connection_was_left_open_to_is_copied()
    {
        await using var left = new NpgsqlConnection();

        var template = new PostgresTemplate(async connectionString =>
        {
            left.ConnectionString = connectionString + ";Pooling=false";
            await left.OpenAsync();
        });

        await using var copy = await template.CopyAsync();

        await ExecuteAsync(copy.ConnectionString, "SELECT 1");
    }

    [Test]
    public async Task A_schema_that_fails_fails_every_copy_with_its_reason_and_is_not_tried_again()
    {
        var creations = 0;
        var connectionString = string.Empty;

        var template = new PostgresTemplate(async created =>
        {
            Interlocked.Increment(ref creations);
            connectionString = created;
            await ExecuteAsync(created, "CREATE TABLE note (id no_such_type)");
        });

        for (var copy = 0; copy < 3; copy++)
        {
            await Assert
                .That(async () => await template.CopyAsync())
                .Throws<PostgresException>()
                .WithMessageContaining("no_such_type");
        }

        await Assert.That(creations).IsEqualTo(1);

        var refusal = await Assert
            .That(async () => await ExecuteAsync(connectionString, "SELECT 1"))
            .Throws<PostgresException>();

        await Assert.That(refusal!.SqlState).IsEqualTo(PostgresErrorCodes.InvalidCatalogName);
    }

    private static async Task<List<string>> CatalogAsync(string connectionString)
    {
        var lines = await DatabaseCatalog.OfPostgreSqlAsync(connectionString);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(Access, connection);
        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            lines.Add(reader.GetString(0));
        }

        return lines;
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
