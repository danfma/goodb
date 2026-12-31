using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Revenue;
using Goodb.Providers.ConformanceTests.Schema.RevenueApart;
using Testcontainers.PostgreSql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Views that <c>EnsureCreatedAsync</c> makes (099), read as an entity is.</summary>
public sealed class ViewReadConformanceTests
{
    private static readonly DateTime Morning = new(2026, 1, 2, 8, 0, 0, DateTimeKind.Utc);

    private static readonly Guid Code = new("0f8fad5b-d9cb-469f-a165-70867728950e");

    private static readonly Guid OtherCode = new("7c9e6679-7425-40de-944b-e07fc1f90ae7");

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_view_over_a_group_is_compared_and_ordered_as_its_types_are(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var top = await session.RevenueTop(least: 9m, count: 5);

        await Assert.That(top.Select(x => x.Shop.Id)).IsEquivalentTo([2, 1]);
        await Assert.That(top.Select(x => x.Total)).IsEquivalentTo([100.25m, 9.5m]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_view_reads_others_and_its_reference_is_followed(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var named = await session.RevenueNamed();

        await Assert
            .That(named.Select(x => $"{x.Shop} {x.Total}"))
            .IsEquivalentTo(["north 9.5", "south 100.25"]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_view_over_a_join_keeps_the_types_of_its_columns(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var lines = await session.RevenueLines(Morning, OtherCode);

        await Assert.That(lines.Select(x => x.Id)).IsEquivalentTo([1, 3]);
        await Assert.That(lines[0].ShopName).IsEqualTo("north");
        await Assert.That(lines[0].Amount).IsEqualTo(9.5m);
        await Assert.That(lines[0].Sold).IsEqualTo(Morning);
        await Assert.That(lines[0].Code).IsEqualTo(Code);
        await Assert.That(lines[0].Note).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_view_is_joined_and_counted(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var latest = await session.RevenueLatest();
        var shops = await session.RevenueShopsWithSales();

        await Assert
            .That(latest.Select(x => $"{x.Id} {x.Name}"))
            .IsEquivalentTo(["2 north", "3 south"]);

        await Assert
            .That(shops.Select(x => $"{x.Name} {x.Views}"))
            .IsEquivalentTo(["north 1", "south 1", "west 0"]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_module_of_views_alone_has_its_schema(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var paid = await session.RevenueApartPaid();

        await Assert.That(paid.Select(x => x.Amount)).IsEquivalentTo([9.5m, 100.25m]);
    }

    // 15:00 in UTC is the next day in Tokyo.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_view_reads_several_queries_as_one_list(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.RevenueAddSale(4, 3, "open", 1m, Morning.AddHours(7), Code, false, null);

        var notes = await session.RevenueNotes();

        await Assert
            .That(notes.Select(x => $"{x.Shop} {x.Label} {x.Day:yyyy-MM-dd}"))
            .IsEquivalentTo([
                "1 big 1 ",
                "1 latest 2026-01-03",
                "2 big 2 ",
                "2 latest 2026-01-02",
                "3 latest 2026-01-03",
            ]);
    }

    [Test]
    [Arguments("postgres", "revenue.open_sale", "revenue.sale")]
    [Arguments("sqlite", "\"revenue.open_sale\"", "\"revenue.sale\"")]
    public async Task A_view_that_the_project_does_not_make_is_read_as_one_that_it_makes(
        string provider,
        string view,
        string table
    )
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await harness.ExecuteAsync(
            $"CREATE VIEW {view} AS SELECT id, shop_id, amount, sold, code, gift, note FROM {table} WHERE status = 'open'"
        );

        var open = await session.RevenueOpen(least: 9m, Code);

        await Assert.That(open.Count).IsEqualTo(1);
        await Assert.That(open[0].Id).IsEqualTo(2);
        await Assert.That(open[0].Shop).IsEqualTo("north");
        await Assert.That(open[0].Amount).IsEqualTo(50m);
        await Assert.That(open[0].Sold).IsEqualTo(Morning.AddDays(1));
        await Assert.That(open[0].Code).IsEqualTo(Code);
        await Assert.That(open[0].Remark).IsEqualTo("later");
    }

    [Test]
    public async Task Making_the_schema_again_leaves_the_views_and_makes_those_that_are_missing()
    {
        await using var postgres = await SeededAsync("postgres");
        await postgres.ExecuteAsync("DROP VIEW revenue.aged_revenue");
        await GoodbPostgres.EnsureCreatedAsync(postgres.ConnectionString);

        await using var sqlite = await SeededAsync("sqlite");
        await sqlite.ExecuteAsync("DROP VIEW \"revenue.aged_revenue\"");
        await GoodbSqlite.EnsureCreatedAsync(sqlite.ConnectionString);

        foreach (var harness in new[] { postgres, sqlite })
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            await Assert.That((await session.RevenueNamed()).Count).IsEqualTo(2);
        }
    }

    [Test]
    public async Task A_server_without_security_invoker_is_refused_before_anything_is_made()
    {
        await using var server = new PostgreSqlBuilder("postgres:14-alpine").Build();
        await server.StartAsync();

        await Assert
            .That(async () => await GoodbPostgres.EnsureCreatedAsync(server.GetConnectionString()))
            .Throws<InvalidOperationException>()
            .WithMessageContaining(
                "ORM690: A view needs PostgreSQL 15, for 'security_invoker'; this server is 14."
            );
    }

    private static async Task<ProviderHarness> SeededAsync(string provider)
    {
        var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.RevenueAddShop(1, "north");
        await session.RevenueAddShop(2, "south");
        await session.RevenueAddShop(3, "west");
        await session.RevenueAddSale(1, 1, "paid", 9.5m, Morning, Code, false, null);
        await session.RevenueAddSale(2, 1, "open", 50m, Morning.AddDays(1), Code, true, "later");
        await session.RevenueAddSale(3, 2, "paid", 100.25m, Morning.AddHours(1), Code, false, null);

        return harness;
    }
}
