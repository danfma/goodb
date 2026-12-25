using Goodb.Providers.ConformanceTests.Schema.Catalog;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Composed predicates choose the same rows on every provider (016, FR-001 to FR-005).</summary>
public sealed class PredicateConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Predicates_choose_exactly_their_rows(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await TicketBoard.SeedAsync(session);

        await Expect(session.TicketsPublishedOrOwned(TicketBoard.Ada), "a-published");
        await Expect(session.TicketsByPrecedence("draft", 2), "b-draft-done,c-draft-owned");
        await Expect(session.TicketsByPrecedence("draft", 100), "b-draft-done");
        await Expect(session.TicketsGrouped("draft", 5), "b-draft-done");

        await Expect(
            session.TicketsOpen(),
            "a-published,c-draft-owned,d-annotated,e-quoted,urgent"
        );

        await Expect(session.TicketsOrderedInterval(), "a-published,d-annotated");
        await Expect(session.TicketsOwnedByName("ada"), "d-annotated,e-quoted,urgent");

        await Expect(
            session.TicketsWithoutOwner(),
            "a-published,b-draft-done,c-draft-owned,urgent"
        );

        await Expect(session.TicketsAnnotated(), "d-annotated");
        await Expect(session.TicketsTouching(9), "d-annotated,e-quoted");
    }

    private static async Task Expect(IAsyncEnumerable<Ticket> tickets, string titles) =>
        await Assert.That(await TicketBoard.TitlesAsync(tickets)).IsEqualTo(titles);
}
