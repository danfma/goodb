using Goodb.Abstractions.Sessions;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Calls;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 066: a <c>@default</c> that a function of the database gives, on both databases.</summary>
public sealed class DefaultCallConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_insert_calls_the_function_and_returns_the_key_it_wrote(string provider)
    {
        await using var database = await CallDatabase.CreateAsync(provider);
        await using var session = await database.Factory.OpenSessionAsync();

        var first = await session.AddProduct("chair");
        var second = await session.AddProduct("table");

        await Assert.That(first.Id).IsNotEqualTo(Guid.Empty);
        await Assert.That(first.Id).IsNotEqualTo(second.Id);
        await Assert.That(first.Token).IsNotEqualTo(first.Id);
        await Assert.That(first.Code).IsEqualTo("ababab");
        await Assert.That(first.Rank).IsEqualTo((short)5);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_a_command_assigns_is_written(string provider)
    {
        await using var database = await CallDatabase.CreateAsync(provider);
        await using var session = await database.Factory.OpenSessionAsync();
        var id = Guid.CreateVersion7();

        var product = await session.AddCodedProduct(id, "own", "chair");

        await Assert.That(product.Id).IsEqualTo(id);
        await Assert.That(product.Code).IsEqualTo("own");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_binding_and_a_reference_hold_the_key_that_was_written(string provider)
    {
        await using var database = await CallDatabase.CreateAsync(provider);
        await using var session = await database.Factory.OpenSessionAsync();

        await session.AddNotedProduct("chair", "four legs");
        await session.AddNotedProduct("table", "one top");

        var notes = await session.Notes().ToListAsync();

        await Assert
            .That(notes.Select(x => $"{x.Name}: {x.Text}"))
            .IsEquivalentTo(["chair: four legs", "table: one top"]);
    }

    // What another program inserts, several rows at once: the column calls the function for each.
    [Test]
    public async Task The_column_of_PostgreSQL_calls_the_function_for_each_row()
    {
        await using var database = await CallDatabase.CreateAsync("postgres");

        await database.Harness.ExecuteAsync(
            "INSERT INTO calls.product (name) VALUES ('a'), ('b'), ('c')"
        );

        var counted = await database.Harness.RowsAsync(
            "SELECT count(DISTINCT id) + count(DISTINCT token) FROM calls.product WHERE code = 'ababab' AND rank = 5"
        );

        await Assert.That(counted).IsEquivalentTo(["6"]);
    }

    [Test]
    public async Task The_column_of_SQLite_calls_the_function_for_each_row()
    {
        await using var database = await CallDatabase.CreateAsync("sqlite");
        await using var connection = new SqliteConnection(database.Harness.ConnectionString);
        await connection.OpenAsync();
        CallDatabase.Register(connection);
        await using var command = connection.CreateCommand();

        command.CommandText =
            "INSERT INTO \"calls.product\" (name) VALUES ('a'), ('b'), ('c'); "
            + "SELECT count(DISTINCT id) + count(DISTINCT token) FROM \"calls.product\" WHERE code = 'ababab' AND rank = 5";

        await Assert.That(await command.ExecuteScalarAsync()).IsEqualTo(6L);
    }

    // The part of the key that the row shares is filled by the function, and compared by the database (040).
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_shared_part_that_a_function_fills_is_compared(string provider)
    {
        await using var database = await CallDatabase.CreateAsync(provider);
        await using var session = await database.Factory.OpenSessionAsync();
        await session.AddSchool(7, 1);
        await session.AddSchool(8, 1);

        var enrolled = await session.Enroll(1, new SchoolKey(7, 1));

        await Assert.That(enrolled.TenantId).IsEqualTo(7);

        await Assert
            .That(async () => await session.Enroll(2, new SchoolKey(8, 1)))
            .Throws<Exception>();
    }

    // The tables of the harness; SQLite is given the functions that the program of a user would register.
    private sealed class CallDatabase : IAsyncDisposable
    {
        private readonly ISessionFactory? _registering;

        private CallDatabase(ProviderHarness harness, ISessionFactory? registering)
        {
            Harness = harness;
            _registering = registering;
        }

        public ProviderHarness Harness { get; }

        public ISessionFactory Factory => _registering ?? Harness.Factory;

        public static async Task<CallDatabase> CreateAsync(string provider)
        {
            var harness = await ProviderHarness.CreateAsync(provider);

            var registering =
                provider == "sqlite"
                    ? GoodbSqlite.CreateSessionFactory(
                        harness.ConnectionString,
                        new SqliteOptions { ConfigureConnection = Register }
                    )
                    : null;

            return new CallDatabase(harness, registering);
        }

        // A Uuid is stored by goodb as a text in upper case, and a function that gives one has to give that.
        public static void Register(SqliteConnection connection)
        {
            connection.CreateFunction(
                "calls_new_id",
                () => Guid.NewGuid().ToString("D").ToUpperInvariant()
            );

            connection.CreateFunction(
                "calls_repeated",
                (string value, int times) => string.Concat(Enumerable.Repeat(value, times))
            );
        }

        public async ValueTask DisposeAsync()
        {
            if (_registering is not null)
            {
                await _registering.DisposeAsync();
            }

            await Harness.DisposeAsync();
        }
    }
}
