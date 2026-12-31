using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Catalog;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A <c>where … when</c> is part of the command only when its values were supplied (016, FR-012).</summary>
public sealed class ConditionalClauseConformanceTests
{
    private const string Open = "a-published,c-draft-owned,d-annotated,e-quoted,urgent";
    private const string All = "a-published,b-draft-done,c-draft-owned,d-annotated,e-quoted,urgent";
    private const string Owned = "d-annotated,e-quoted";

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Exactly_the_supplied_clauses_apply(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Expect(session, Open);
        await Expect(session, "c-draft-owned", text: "draft");
        await Expect(session, "urgent", text: "urgent");
        await Expect(session, Owned, owner: "ada");
        await Expect(session, "c-draft-owned,d-annotated,e-quoted", low: 2, high: 3);
        await Expect(session, "c-draft-owned,d-annotated,e-quoted,urgent", flag: true);

        // 'when @flag' asks whether the value was supplied, not whether it is true.
        await Expect(session, "c-draft-owned,d-annotated,e-quoted,urgent", flag: false);

        // A clause that names two values applies only with both.
        await Expect(session, Open, low: 3);
        await Expect(session, Open, high: 1);
        await Expect(session, Owned, text: "review", owner: "ada", low: 2, high: 2, flag: true);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_statement_without_a_fixed_condition_keeps_its_clauses(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await TicketBoard.TitlesAsync(session.TicketsAny())).IsEqualTo(All);

        await Assert
            .That(await TicketBoard.TitlesAsync(session.TicketsAny(status: "draft")))
            .IsEqualTo("b-draft-done,c-draft-owned");

        await Assert
            .That(await TicketBoard.TitlesAsync(session.TicketsAny(priority: 7)))
            .IsEqualTo("b-draft-done,urgent");

        await Assert
            .That(await TicketBoard.TitlesAsync(session.TicketsAny("draft", 7)))
            .IsEqualTo("b-draft-done");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_is_left_out_is_what_the_query_says(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert
            .That(await TicketBoard.TitlesAsync(session.TicketsFrom(null)))
            .IsEqualTo("c-draft-owned,d-annotated,e-quoted,urgent");

        await Assert
            .That(await TicketBoard.TitlesAsync(session.TicketsFrom("draft")))
            .IsEqualTo("c-draft-owned");

        await Assert
            .That(await TicketBoard.TitlesAsync(session.TicketsFrom(null, least: 0)))
            .IsEqualTo(Open);

        await Assert
            .That(await TicketBoard.TitlesAsync(session.TicketsFrom(null, except: "urgent")))
            .IsEqualTo("c-draft-owned,d-annotated,e-quoted");

        await Assert
            .That(await TicketBoard.TitlesAsync(session.TicketsFrom(null, done: true)))
            .IsEqualTo("b-draft-done");

        await Assert
            .That(await TicketBoard.TitlesAsync(session.TicketsFrom(null, size: 1)))
            .IsEqualTo("c-draft-owned");

        await Assert
            .That(await TicketBoard.TitlesAsync(session.TicketsFrom(null, size: null)))
            .IsEqualTo("c-draft-owned,d-annotated,e-quoted,urgent");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Shaped_and_composed_results_keep_their_fields(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        var cards = await session.TicketCards(owner: "ada", status: "review").ToListAsync();

        await Assert
            .That(string.Join(",", cards.Select(x => $"{x.Title}:{x.Owner?.Name}")))
            .IsEqualTo("d-annotated:ada,e-quoted:ada");

        await Assert.That((await session.TicketCards().ToListAsync()).Count).IsEqualTo(6);

        var owners = await session.TicketOwners("ada").ToListAsync();

        await Assert
            .That(string.Join(",", owners.Select(x => $"{x.Title}:{x.Owner}")))
            .IsEqualTo("d-annotated:ada,e-quoted:ada");

        await Assert.That((await session.TicketOwners().ToListAsync()).Count).IsEqualTo(6);

        var dtos = await session.TicketOwnerDtos("ada").ToListAsync();

        await Assert
            .That(dtos)
            .IsEquivalentTo([
                new TicketOwnerDto("d-annotated", "ada"),
                new TicketOwnerDto("e-quoted", "ada"),
            ]);

        await Assert.That((await session.TicketOwnerDtos().ToListAsync()).Count).IsEqualTo(6);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_shape_with_a_collection_is_filtered_conditionally(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var article = Guid.NewGuid();
        await session.CreateAuthorWithArticle(Guid.NewGuid(), "ada", article, "notes");
        await session.CreateAuthorWithArticle(Guid.NewGuid(), "grace", Guid.NewGuid(), "compilers");
        await session.CreateTag(Guid.NewGuid(), "math", article);

        var every = await session.TaggedArticles().ToListAsync();
        await Assert.That(every.Count).IsEqualTo(2);

        var hers = await session.TaggedArticles(writer: "ada").ToListAsync();
        await Assert.That(hers.Single().Tags.Single().Label).IsEqualTo("math");

        var none = await session.TaggedArticles("ada", "compilers").ToListAsync();
        await Assert.That(none.Count).IsEqualTo(0);
    }

    private static async Task<ISession> SeededAsync(ProviderHarness harness)
    {
        var session = await harness.Factory.OpenSessionAsync();
        await TicketBoard.SeedAsync(session);

        return session;
    }

    private static async Task Expect(
        ISession session,
        string titles,
        string? text = null,
        string? owner = null,
        int? low = null,
        int? high = null,
        bool? flag = null
    )
    {
        var tickets = session.TicketsFiltered(false, text, owner, low, high, flag);

        await Assert.That(await TicketBoard.TitlesAsync(tickets)).IsEqualTo(titles);
    }
}
