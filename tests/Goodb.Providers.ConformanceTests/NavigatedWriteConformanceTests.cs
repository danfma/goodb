using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Catalog;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary><c>update</c> and <c>delete</c> touch exactly the rows their predicate chooses (016, FR-006).</summary>
public sealed class NavigatedWriteConformanceTests
{
    private const string All = "a-published,b-draft-done,c-draft-owned,d-annotated,e-quoted,urgent";

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_write_filtered_through_a_relationship_touches_only_its_rows(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.RestateTicketsOf("nobody", "x")).IsEqualTo(0);
        await Assert.That(await session.RestateTicketsOf("ada", "moved")).IsEqualTo(2);

        await Assert
            .That(await TicketBoard.TitlesAsync(session.TicketsAny(status: "moved")))
            .IsEqualTo("d-annotated,e-quoted");

        await Assert.That(await session.DeleteTicketsOfOrTitled("ada", "urgent")).IsEqualTo(3);

        await Assert
            .That(await TicketBoard.TitlesAsync(session.TicketsAny()))
            .IsEqualTo("a-published,b-draft-done,c-draft-owned");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Composed_predicates_choose_the_rows_of_a_write(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.PurgeTickets()).IsEqualTo(2);

        await Assert
            .That(await TicketBoard.TitlesAsync(session.TicketsAny()))
            .IsEqualTo("a-published,b-draft-done,d-annotated,e-quoted");

        await Assert.That(await session.DeleteUnownedTickets()).IsEqualTo(2);

        await Assert
            .That(await TicketBoard.TitlesAsync(session.TicketsAny()))
            .IsEqualTo("d-annotated,e-quoted");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Clauses_of_both_kinds_apply_together(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.EscalateReviews(["ada"], 5)).IsEqualTo(2);

        await Assert
            .That(await TicketBoard.TitlesAsync(session.TicketsAny(priority: 5)))
            .IsEqualTo("b-draft-done,d-annotated,e-quoted,urgent");

        await Assert.That(await session.EscalateReviews([], 50)).IsEqualTo(0);

        await Assert.That(await session.RestateAndDelete("ada", "done", "e-quoted")).IsEqualTo(1);

        await Assert
            .That(await TicketBoard.TitlesAsync(session.TicketsAny(status: "done")))
            .IsEqualTo("d-annotated");

        await Assert
            .That((await TicketBoard.TitlesAsync(session.TicketsAny())).Length)
            .IsEqualTo(All.Length - ",e-quoted".Length);
    }

    // Only the direct children match: the rows are chosen before any of them is renamed.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_filter_that_reads_the_written_table_sees_it_as_it_was(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var (root, chapter) = (Guid.NewGuid(), Guid.NewGuid());
        await session.CreateRootSection(root, "book");
        await session.CreateSection(chapter, "book", root);
        await session.CreateSection(Guid.NewGuid(), "paragraph", chapter);

        await Assert.That(await session.RenameBelow("book", "renamed")).IsEqualTo(2);
        await Assert.That(await session.RenameBelow("book", "again")).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_text_literal_is_written_unchanged(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.AnnotateUrgentTickets()).IsEqualTo(1);

        var urgent = await session.TicketsFiltered(false, text: "urgent").SingleAsync();

        await Assert.That(urgent.Note).IsEqualTo("say \"it's\" \\ done\n\ttwice");
    }

    private static async Task<ISession> SeededAsync(ProviderHarness harness)
    {
        var session = await harness.Factory.OpenSessionAsync();
        await TicketBoard.SeedAsync(session);

        return session;
    }
}
