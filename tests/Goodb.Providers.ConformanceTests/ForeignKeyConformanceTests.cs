using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Refs;
using Microsoft.Data.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 024: a to-one reference is a foreign key, on both databases.</summary>
public sealed class ForeignKeyConformanceTests
{
    private const string Refused = "foreign key violation";
    private const string Accepted = "accepted";

    private static readonly string[] ForeignKeys =
    [
        "city_country_id_fkey",
        "node_parent_id_fkey",
        "player_team_id_fkey",
        "store_region_id_fkey",
        "team_captain_id_fkey",
    ];

    [Test]
    public async Task A_row_that_refers_to_nothing_is_refused()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
            [
                await Outcome(harness, s => s.AddPlayer(1, 99)),
                await Outcome(harness, s => s.AddNode(2, 99)),
                await Outcome(harness, s => s.AddCity(1, 99)),
                await Outcome(harness, s => s.AddStore(1, 99)),
            ]
        );

        var expected = new[] { Refused, Refused, Refused, Refused };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task A_row_that_refers_to_a_row_or_to_none_is_accepted()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
            [
                await Outcome(harness, s => s.AddTeam(1)),
                await Outcome(harness, s => s.AddPlayer(1, 1)),
                await Outcome(harness, s => s.SetCaptain(1, 1)),
                await Outcome(harness, s => s.AddRoot(1)),
                await Outcome(harness, s => s.AddNode(2, 1)),
                await Outcome(harness, s => s.AddNode(3, 3)),
                await Outcome(harness, s => s.AddCountry(55)),
                await Outcome(harness, s => s.AddCity(1, 55)),
                await Outcome(harness, s => s.AddRegion(7)),
                await Outcome(harness, s => s.AddStore(1, 7)),
            ]
        );

        await Assert.That(postgres.Distinct()).IsEquivalentTo(new[] { Accepted });
        await Assert.That(sqlite.Distinct()).IsEquivalentTo(new[] { Accepted });
    }

    [Test]
    public async Task A_row_that_is_referred_to_cannot_be_deleted()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await Outcome(harness, s => s.AddTeam(1));
            await Outcome(harness, s => s.AddPlayer(1, 1));
            await Outcome(harness, s => s.SetCaptain(1, 1));
            await Outcome(harness, s => s.AddRoot(1));
            await Outcome(harness, s => s.AddNode(2, 1));

            return
            [
                await Outcome(harness, s => s.RemovePlayer(1)),
                await Outcome(harness, s => s.RemoveNode(1)),
            ];
        });

        await Assert.That(postgres).IsEquivalentTo(new[] { Refused, Refused });
        await Assert.That(sqlite).IsEquivalentTo(new[] { Refused, Refused });
    }

    [Test]
    public async Task Postgres_names_each_foreign_key_after_its_table_and_column()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        await Assert.That(await PostgresForeignKeys(harness)).IsEquivalentTo(ForeignKeys);
    }

    [Test]
    public async Task Sqlite_names_each_foreign_key_after_its_table_and_column()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var connection = new SqliteConnection(harness.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();

        command.CommandText =
            "SELECT group_concat(sql, ' ') FROM sqlite_master WHERE type = 'table'";

        var ddl = (string)(await command.ExecuteScalarAsync())!;

        foreach (var name in ForeignKeys)
        {
            await Assert.That(ddl).Contains($"CONSTRAINT \"{name}\" FOREIGN KEY");
        }
    }

    [Test]
    public async Task Postgres_keeps_apart_foreign_keys_whose_names_are_too_long()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        var names = await PostgresForeignKeys(harness, "longnames");

        await Assert.That(names.Distinct().Count()).IsEqualTo(2);

        await Assert
            .That(names.All(x => x.Length <= 63 && x.EndsWith("_fkey", StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Creating_the_schema_again_changes_nothing(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        if (provider == "postgres")
        {
            await GoodbPostgres.EnsureCreatedAsync(harness.ConnectionString);
        }
        else
        {
            await GoodbSqlite.EnsureCreatedAsync(harness.ConnectionString);
        }

        await Assert.That(await Outcome(harness, s => s.AddPlayer(1, 99))).IsEqualTo(Refused);
    }

    // As every other constraint: a migration is what changes a table that exists.
    [Test]
    public async Task Postgres_schema_creation_leaves_a_table_that_exists_as_it_is()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        await Execute(
            harness,
            "ALTER TABLE \"refs\".\"city\" DROP CONSTRAINT \"city_country_id_fkey\"; "
                + "INSERT INTO \"refs\".\"city\" VALUES (1, 99); "
                + "DROP TABLE \"refs\".\"store\""
        );

        await GoodbPostgres.EnsureCreatedAsync(harness.ConnectionString);

        var kept = ForeignKeys.Where(x => x != "city_country_id_fkey");
        await Assert.That(await PostgresForeignKeys(harness)).IsEquivalentTo(kept);
    }

    [Test]
    [Arguments("Foreign Keys=False")]
    [Arguments("foreign keys=false")]
    public async Task Sqlite_refuses_a_connection_string_that_turns_foreign_keys_off(string option)
    {
        await Assert
            .That(() =>
                GoodbSqlite.CreateSessionFactory(
                    $"Data Source=off;Mode=Memory;Cache=Shared;{option}"
                )
            )
            .Throws<ArgumentException>()
            .WithMessageContaining("Foreign Keys");
    }

    // A pooled connection keeps what it was last told, and the next session is given it.
    [Test]
    public async Task Sqlite_enforces_foreign_keys_on_a_pooled_connection_that_had_them_off()
    {
        var path = Path.Combine(Path.GetTempPath(), $"goodb_fk_{Guid.NewGuid():N}.db");

        var connectionString = $"Data Source={path}";

        try
        {
            await GoodbSqlite.EnsureCreatedAsync(connectionString);
            await using var dataSource = GoodbSqlite.CreateDataSource(connectionString);

            await using (var other = await dataSource.OpenAsync())
            {
                await other.ExecuteAsync(
                    new AdmittedStatement(new PreparedStatement("PRAGMA foreign_keys = OFF"))
                );
            }

            await using var factory = GoodbSqlite.CreateSessionFactory(connectionString);

            await using var session = await factory.OpenSessionAsync();

            await Assert.That(await Outcome(session, s => s.AddPlayer(1, 99))).IsEqualTo(Refused);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    private static async Task<string> Outcome<T>(
        ProviderHarness harness,
        Func<ISession, ValueTask<T>> write
    )
    {
        await using var session = await harness.Factory.OpenSessionAsync();

        return await Outcome(session, write);
    }

    private static async Task<string> Outcome<T>(
        ISession session,
        Func<ISession, ValueTask<T>> write
    )
    {
        try
        {
            await write(session);

            return Accepted;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            return Refused;
        }
        catch (SqliteException ex) when (ex.SqliteExtendedErrorCode == 787)
        {
            return Refused;
        }
    }

    private static async Task Execute(ProviderHarness harness, string sql)
    {
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<List<string>> PostgresForeignKeys(
        ProviderHarness harness,
        string schema = "refs"
    )
    {
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();

        command.CommandText =
            "SELECT conname FROM pg_constraint WHERE contype = 'f' "
            + $"AND connamespace = '{schema}'::regnamespace ORDER BY conname";

        await using var reader = await command.ExecuteReaderAsync();

        var names = new List<string>();

        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }
}
