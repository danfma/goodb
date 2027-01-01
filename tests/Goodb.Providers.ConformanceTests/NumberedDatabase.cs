using Goodb.Abstractions.Sessions;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.NestedLets;

namespace Goodb.Providers.ConformanceTests;

// Each call of its functions gives the next number.
internal sealed class NumberedDatabase(ProviderHarness harness, ISessionFactory? registering)
    : IAsyncDisposable
{
    private const string Functions = """
        CREATE SEQUENCE nested_lets.numbers;
        CREATE FUNCTION nested_lets.next_number() RETURNS bigint LANGUAGE plpgsql VOLATILE COST 100000
          AS 'BEGIN RETURN nextval(''nested_lets.numbers''); END';
        CREATE FUNCTION nested_lets.doubled(value integer) RETURNS integer LANGUAGE plpgsql STABLE
          AS 'BEGIN RETURN value * 2; END';
        CREATE FUNCTION nested_lets.next_after(value integer) RETURNS bigint LANGUAGE plpgsql VOLATILE COST 100000
          AS 'BEGIN RETURN nextval(''nested_lets.numbers''); END';
        CREATE FUNCTION nested_lets.next_named(value text) RETURNS bigint LANGUAGE plpgsql VOLATILE COST 100000
          AS 'BEGIN RETURN nextval(''nested_lets.numbers''); END';
        """;

    private long _last;

    public static async Task<NumberedDatabase> CreateAsync(string provider)
    {
        var harness = await ProviderHarness.CreateAsync(provider);
        NumberedDatabase? made = null;

        var registering =
            provider == "sqlite"
                ? GoodbSqlite.CreateSessionFactory(
                    harness.ConnectionString,
                    new SqliteOptions
                    {
                        ConfigureConnection = connection =>
                        {
                            connection.CreateFunction("calls_next_number", () => made!.Next());

                            connection.CreateFunction(
                                "calls_doubled",
                                (long value) => value * 2,
                                isDeterministic: true
                            );

                            connection.CreateFunction("calls_next_after", (long _) => made!.Next());

                            connection.CreateFunction(
                                "calls_next_named",
                                (string _) => made!.Next()
                            );
                        },
                    }
                )
                : null;

        made = new NumberedDatabase(harness, registering);

        if (registering is null)
        {
            await harness.ExecuteAsync(Functions);
        }

        await made.FillAsync();

        return made;
    }

    public ValueTask<ISession> OpenSessionAsync() =>
        (registering ?? harness.Factory).OpenSessionAsync();

    /// <summary>Makes the next number the first one again.</summary>
    public async Task RestartAsync()
    {
        _last = 0;

        if (registering is null)
        {
            await harness.ExecuteAsync("ALTER SEQUENCE nested_lets.numbers RESTART");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (registering is not null)
        {
            await registering.DisposeAsync();
        }

        await harness.DisposeAsync();
    }

    private long Next() => ++_last;

    private async Task FillAsync()
    {
        await using var session = await OpenSessionAsync();

        foreach (var (id, name) in new[] { (1, "a"), (2, "a"), (3, "b"), (4, "b") })
        {
            await session.AddOwner(id, name);
        }

        foreach (var (id, owner) in new[] { (1, 1), (2, 1), (3, 2), (4, 3), (5, 4) })
        {
            await session.AddItem(id, owner);
        }

        foreach (var (line, place) in new[] { (1, 1), (1, 2), (2, 1) })
        {
            await session.AddSpot(line, place);
        }
    }
}
