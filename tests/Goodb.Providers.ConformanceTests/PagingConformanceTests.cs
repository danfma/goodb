using System.Text.RegularExpressions;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Catalog;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary><c>skip</c> and <c>take</c> choose the same page on every provider (016, FR-014, FR-015 and FR-021).</summary>
public sealed class PagingConformanceTests
{
    private const string All = "a-published,b-draft-done,c-draft-owned,d-annotated,e-quoted,urgent";

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Consecutive_pages_return_each_row_once(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await TicketBoard.SeedAsync(session);
        var pages = new List<string>();

        for (var offset = 0; offset < 6; offset += 4)
        {
            pages.Add(await TicketBoard.TitlesAsync(session.TicketPage(offset, 4)));
        }

        await Assert.That(string.Join(",", pages)).IsEqualTo(All);
        await Expect(session.TicketPage(0, 0), string.Empty);
        await Expect(session.TicketsFirstTwo(), "urgent,e-quoted");
        await Expect(session.TicketsAfter(4), "e-quoted,urgent");
        await Assert.That(() => session.TicketPage(-1, 1)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => session.TicketPage(0, -1)).Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_omitted_side_of_the_window_is_open(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await TicketBoard.SeedAsync(session);

        await Expect(session.TicketWindow(), All);
        await Expect(session.TicketWindow(offset: 4), "e-quoted,urgent");
        await Expect(session.TicketWindow(size: 2), "a-published,b-draft-done");
        await Expect(session.TicketWindow(offset: 1, size: 2), "b-draft-done,c-draft-owned");
        await Expect(session.TicketWindow("draft", offset: 1), "c-draft-owned");

        await Assert
            .That(() => session.TicketWindow(size: -1))
            .Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_page_counts_root_rows_not_collection_items(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedArticlesAsync(session);

        var page = await session.ArticlePage(offset: 1, size: 2).ToListAsync();
        await Assert.That(Describe(page.Select(x => (x.Title, x.Tags.Count)))).IsEqualTo("c:3,b:2");

        var hers = await session.ArticlePage(offset: 0, size: 5, writer: "ada").ToListAsync();
        await Assert.That(Describe(hers.Select(x => (x.Title, x.Tags.Count)))).IsEqualTo("c:3,a:1");

        var rest = await session.ArticlesAfter(2).ToListAsync();
        await Assert.That(Describe(rest.Select(x => (x.Title, x.Tags.Count)))).IsEqualTo("c:3,d:4");
    }

    [Test]
    public async Task Only_the_children_of_the_page_are_read()
    {
        await using var harness = await ProviderHarness.CreateExplainingPostgresAsync();
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedArticlesAsync(session);

        var page = await session.ArticlePage(offset: 1, size: 2).ToListAsync();
        await Assert.That(page.Count).IsEqualTo(2);

        // The server may log the plan a moment after it returns the rows.
        var reads = await ChildReadsAsync(harness);

        // Four articles exist; the collection is read once per article of the page.
        await Assert.That(reads).IsEqualTo("2");
    }

    private static async Task<string> ChildReadsAsync(ProviderHarness harness)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var log = await harness.ServerLogAsync();

            var loops = Regex
                .Matches(log, @"Scan[^\n]* on tag tags [^\n]*\(actual [^\n)]*loops=(\d+)\)")
                .Select(x => x.Groups[1].Value)
                .ToList();

            if (loops.Count > 0)
            {
                return string.Join(",", loops);
            }

            await Task.Delay(100);
        }

        return "no plan logged";
    }

    // Titles a to d with 1 to 4 tags; 'a' and 'c' are written by ada.
    internal static async Task SeedArticlesAsync(ISession session)
    {
        var titles = new[] { "a", "b", "c", "d" };

        for (var i = 0; i < titles.Length; i++)
        {
            var article = Guid.NewGuid();
            var writer = i % 2 == 0 ? "ada" : "grace";
            await session.CreateAuthorWithArticle(Guid.NewGuid(), writer, article, titles[i]);

            for (var tag = 0; tag <= i; tag++)
            {
                await session.CreateTag(Guid.NewGuid(), $"{titles[i]}{tag}", article);
            }
        }
    }

    private static string Describe(IEnumerable<(string Title, int Tags)> rows) =>
        string.Join(",", rows.Select(x => $"{x.Title}:{x.Tags}"));

    private static async Task Expect(IAsyncEnumerable<Ticket> tickets, string titles) =>
        await Assert.That(await TicketBoard.TitlesAsync(tickets)).IsEqualTo(titles);
}
