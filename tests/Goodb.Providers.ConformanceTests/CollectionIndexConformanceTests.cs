using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Positions;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A list with <c>index:</c> keeps the position of its elements (034), on both databases.</summary>
public sealed class CollectionIndexConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_element_takes_the_next_position_of_its_owner(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddInvoice(1);
        await session.AddInvoice(2);

        await Assert.That(await session.AddLine(1, "a")).IsEqualTo(0);
        await Assert.That(await session.AddLine(1, "b")).IsEqualTo(1);
        await Assert.That(await session.AddLine(2, "c")).IsEqualTo(0);
        await Assert.That(await session.AddNote(1, 1, "a")).IsEqualTo((short)1);
        await Assert.That(await session.AddNote(2, 1, "b")).IsEqualTo((short)2);
        await Assert.That(await session.AddNote(3, 2, "c")).IsEqualTo((short)1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_assigned_position_is_kept_and_gaps_stay(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddInvoice(1);

        var last = await session.AddLineAt(1, 7, "last");
        var first = await session.AddLineAt(1, -3, "first");

        await Assert.That(await session.AddLine(1, "after")).IsEqualTo(8);

        var moved = await session.AddLineAt(1, 7, "tie");
        await session.MoveLine(first, 9);
        await session.RemoveLine(last);

        var lines = (await session.Invoices().ToListAsync())[0].Lines;

        await Assert
            .That(lines.Select(x => x.Text).SequenceEqual(["tie", "after", "first"]))
            .IsTrue();

        await Assert.That(lines.Select(x => x.Position).SequenceEqual([7, 8, 9])).IsTrue();
        await Assert.That(lines[0].Id).IsEqualTo(moved);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Elements_of_one_position_are_ordered_by_their_key(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddInvoice(1);
        var first = await session.AddLineAt(1, 5, "z");
        var second = await session.AddLineAt(1, 5, "a");
        await session.MoveLine(first, 5);

        var lines = (await session.Invoices().ToListAsync())[0].Lines;

        await Assert.That(lines.Select(x => x.Id).SequenceEqual([first, second])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_owner_may_be_computed_or_the_result_of_a_binding(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert.That(await session.AddInvoiceWithLines(2)).IsEqualTo(1);

        var after = await session.AddLineAfter(1, "three");

        await Assert.That(after.Position).IsEqualTo(2);

        var lines = (await session.Invoices().ToListAsync())[0].Lines;

        await Assert.That(lines.Select(x => x.Position).SequenceEqual([0, 1, 2])).IsTrue();

        await Assert
            .That(lines.Select(x => x.Text).SequenceEqual(["one", "two", "three"]))
            .IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_elements_without_an_owner_are_counted_together(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddInvoice(1);

        await Assert.That(await session.AddNote(1, 1, "owned")).IsEqualTo((short)1);
        await Assert.That(await session.AddLooseNote(2, "left out")).IsEqualTo((short)1);
        await Assert.That(await session.AddNoteOfDraft(3, "null")).IsEqualTo((short)2);
        await Assert.That(await session.AddLooseNote(4, "left out")).IsEqualTo((short)3);
        await Assert.That(await session.AddNote(5, 1, "owned")).IsEqualTo((short)2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_upsert_gives_a_position_to_the_row_that_it_inserts_alone(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var plan = Guid.NewGuid();
        await session.AddPlan(plan);

        await Assert.That(await session.PutStep(1, plan, "dig", "a")).IsEqualTo(0L);
        await Assert.That(await session.PutStep(2, plan, "pour", "b")).IsEqualTo(1L);
        await Assert.That(await session.PutStep(3, plan, "dig", "again")).IsEqualTo(0L);

        var steps = (await session.Plans().ToListAsync())[0].Steps;

        await Assert.That(steps.Select(x => x.Position).SequenceEqual([0L, 1L])).IsTrue();
        await Assert.That(steps[0].Note).IsEqualTo("again");
    }

    // The documentation says that opening room fails where the position is unique.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Opening_room_fails_where_the_position_is_unique(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var plan = Guid.NewGuid();
        await session.AddPlan(plan);
        await session.PutStep(1, plan, "dig", "a");
        await session.PutStep(2, plan, "pour", "b");

        await Assert
            .That(async () => await session.OpenRoom(plan, 0))
            .Throws<System.Data.Common.DbException>();
    }

    [Test]
    public async Task Two_inserts_at_once_on_PostgreSQL_are_both_kept_with_one_position()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var second = await harness.Factory.OpenSessionAsync();
        await first.AddInvoice(1);

        await using var one = await first.BeginTransactionAsync();
        await using var two = await second.BeginTransactionAsync();
        var earlier = await second.AddLine(1, "second");
        var later = await first.AddLine(1, "first");
        await one.CommitAsync();
        await two.CommitAsync();

        await Assert.That(earlier).IsEqualTo(0);
        await Assert.That(later).IsEqualTo(0);

        var lines = (await first.Invoices().ToListAsync())[0].Lines;

        await Assert.That(lines.Select(x => x.Text).SequenceEqual(["second", "first"])).IsTrue();
        await Assert.That(lines[0].Id).IsLessThan(lines[1].Id);
    }

    // What the documentation says to write where two elements of one position matter.
    [Test]
    public async Task Inserts_that_update_their_owner_first_take_two_positions_on_PostgreSQL()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var second = await harness.Factory.OpenSessionAsync();
        await first.AddInvoice(1);

        await using var one = await first.BeginTransactionAsync();
        await using var two = await second.BeginTransactionAsync();
        await first.TouchInvoice(1);
        var waiting = second.TouchInvoice(1).AsTask();
        var earlier = await first.AddLine(1, "first");

        // The second waits for the row of the owner that the first holds.
        var finished = await Task.WhenAny(waiting, Task.Delay(TimeSpan.FromMilliseconds(500)));
        await Assert.That(finished == waiting).IsFalse();

        await one.CommitAsync();
        await waiting;
        var later = await second.AddLine(1, "second");
        await two.CommitAsync();

        await Assert.That(earlier).IsEqualTo(0);
        await Assert.That(later).IsEqualTo(1);
    }
}
