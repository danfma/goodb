using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Downstream;
using Goodb.Providers.ConformanceTests.Schema.Upstream;
using Goodb.UserTypes.Domain;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>049 beside the features that landed after it was written, on real databases.</summary>
public sealed class CrossingConformanceTests
{
    // A scalar with a C# type (045) and with a column type (044), a collection read from another entity and an item of
    // a map (047), bytes (054) and a missing reference (052), each of another module.
    [Test]
    public async Task What_crosses_modules_is_written_and_read_the_same_on_both_databases()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            await SeedAsync(session);

            var found = await session
                .PagesByOwner(Email.From("ana@x.org"), "a-1", new byte[] { 1, 2 })
                .ToListAsync();

            await session.Disown(1);
            var all = await session.AllPages().ToListAsync();

            return
            [
                .. found.Select(x =>
                    $"{x.Id}:{string.Join(",", x.Locales.Order())}:{x.One?.Code}:"
                    + $"{Convert.ToHexString(x.One?.Content ?? [])}:{x.Owner?.Email.Value}:{x.Owner?.Born:yyyy-MM-dd}"
                ),
                .. all.Select(x =>
                    $"{x.Id}:{string.Join(",", x.Locales.Order())}:{x.Owner?.Email.Value ?? "-"}"
                ),
            ];
        });

        string[] expected = ["1:en,pt:a-1:0102:ana@x.org:2026-01-02", "1:en,pt:-", "2::bea@x.org"];

        await Assert.That(string.Join('\n', postgres)).IsEqualTo(string.Join('\n', expected));
        await Assert.That(string.Join('\n', sqlite)).IsEqualTo(string.Join('\n', expected));
    }

    // 059: the row of the other module is the one that is locked, and another session skips it.
    [Test]
    public async Task A_row_of_another_module_is_locked_on_postgresql()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var second = await harness.Factory.OpenSessionAsync();

        await SeedAsync(first);

        await using var held = await first.BeginTransactionAsync();
        var locked = await first.HoldPeople().ToListAsync();

        await using var other = await second.BeginTransactionAsync();
        var skipped = await second.HoldPeople().ToListAsync();

        await Assert.That(locked.Count).IsEqualTo(2);
        await Assert.That(skipped).IsEmpty();
    }

    // 041: a policy inherited from a trait of another module reads the session of the module of the entity.
    [Test]
    public async Task A_policy_of_a_trait_of_another_module_holds_the_rows_of_the_entity_on_postgresql()
    {
        await using var owner = await ProviderHarness.CreateAsync("postgres");
        var role = $"crossing_{Guid.NewGuid():N}";

        await owner.ExecuteAsync(
            $"""
            CREATE ROLE {role} LOGIN PASSWORD 'crossing' NOSUPERUSER NOBYPASSRLS;
            GRANT USAGE ON SCHEMA downstream TO {role};
            GRANT SELECT, INSERT ON ALL TABLES IN SCHEMA downstream TO {role};
            """
        );

        var connection = new NpgsqlConnectionStringBuilder(owner.ConnectionString)
        {
            Username = role,
            Password = "crossing",
        }.ConnectionString;

        await using var source = GoodbPostgres.CreateDataSource(
            connection,
            new PostgreSqlOptions()
        );

        await using var factory = new SessionFactory(source);

        await using (var north = await OpenAsync(factory, 1))
        {
            await north.AddNote(1, "north");
        }

        await using var south = await OpenAsync(factory, 2);
        await south.AddNote(2, "south");

        await Assert
            .That((await south.NoteTitles().ToListAsync()).Select(x => x.Title))
            .IsEquivalentTo(["south"]);
    }

    private static ValueTask<ISession> OpenAsync(SessionFactory factory, int branch) =>
        factory.OpenSessionAsync(new DownstreamSessionValues { Branch = branch });

    private static async Task SeedAsync(ISession session)
    {
        await session.AddPage(1, 10, Email.From("ana@x.org"), new DateOnly(2026, 1, 2));
        await session.AddPage(2, 20, Email.From("bea@x.org"), new DateOnly(2026, 3, 4));
        await session.AddLabel("a-1", "en", new byte[] { 1, 2 }, 1);
        await session.AddLabel("a-2", "pt", new byte[] { 3 }, 1);
    }
}
