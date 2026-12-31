using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Pruning;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// <c>any</c> and <c>all</c> in the <c>where</c> of an update and of a delete (104): how many rows are written, and which.
/// </summary>
public sealed class MutationExistenceConformanceTests
{
    // Of owner 1: 1 has a done item and one that is not, 2 a done one, 3 and 4 none. 5 is of owner 2, and has none.
    // The digest of 1 is open and that of 2 is closed; 3 and 4 have none. 1 and 2 are of one region, as 3 and 5 are.
    private const string Untouched = "1 New 10, 2 New 10, 3 New 20, 4 New 30, 5 New 20";

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_update_of_the_rows_with_others(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.CancelFilled(1)).IsEqualTo(2);

        await Assert
            .That(await LeftAsync(session))
            .IsEqualTo("1 Cancelled 10, 2 Cancelled 10, 3 New 20, 4 New 30, 5 New 20");

        await Assert.That(await session.CancelFilled(2)).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_update_of_the_rows_without_others(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.CancelEmpty(1)).IsEqualTo(2);

        await Assert
            .That(await LeftAsync(session))
            .IsEqualTo("1 New 10, 2 New 10, 3 Cancelled 20, 4 Cancelled 30, 5 New 20");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_delete_of_the_rows_with_others(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.DeleteFilled(2)).IsEqualTo(0);
        await Assert.That(await LeftAsync(session)).IsEqualTo(Untouched);
        await Assert.That(await session.DeleteFilled(1)).IsEqualTo(2);
        await Assert.That(await LeftAsync(session)).IsEqualTo("3 New 20, 4 New 30, 5 New 20");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_delete_of_the_rows_without_others(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.DeleteEmpty(1)).IsEqualTo(2);
        await Assert.That(await LeftAsync(session)).IsEqualTo("1 New 10, 2 New 10, 5 New 20");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task All_holds_of_no_rows(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.CloseDone(1)).IsEqualTo(3);

        await Assert
            .That(await LeftAsync(session))
            .IsEqualTo("1 New 10, 2 Closed 10, 3 Closed 20, 4 Closed 30, 5 New 20");

        await Assert.That(await session.DeleteDone(1)).IsEqualTo(3);
        await Assert.That(await LeftAsync(session)).IsEqualTo("1 New 10, 5 New 20");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_missing_reference_is_asked_beside_the_query(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.HoldUndigested(1)).IsEqualTo(3);

        await Assert
            .That(await LeftAsync(session))
            .IsEqualTo("1 Held 10, 2 New 10, 3 Held 20, 4 Held 30, 5 New 20");

        await Assert.That(await session.DeleteUndigested(1)).IsEqualTo(3);
        await Assert.That(await LeftAsync(session)).IsEqualTo("2 New 10, 5 New 20");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_member_of_a_missing_reference_leaves_the_query_to_decide(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.HoldOpenOrEmpty(1)).IsEqualTo(3);

        await Assert
            .That(await LeftAsync(session))
            .IsEqualTo("1 Held 10, 2 New 10, 3 Held 20, 4 Held 30, 5 New 20");

        await Assert.That(await session.DeleteOpenOrEmpty(1)).IsEqualTo(3);
        await Assert.That(await LeftAsync(session)).IsEqualTo("2 New 10, 5 New 20");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_reference_of_the_written_row_is_read_inside_the_query(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        // No other batch has an open or a closed digest, and a missing status equals none.
        await Assert.That(await session.DeleteBesideOpen(1)).IsEqualTo(0);
        await session.AddBatch(6, 2, 60, 1);
        await Assert.That(await session.DeleteBesideOpen(1)).IsEqualTo(1);

        await Assert
            .That(await LeftAsync(session))
            .IsEqualTo("2 New 10, 3 New 20, 4 New 30, 5 New 20, 6 New 60");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_update_sees_its_own_table_as_it_was_before(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.MoveNeighbours(1, 100)).IsEqualTo(3);

        await Assert
            .That(await LeftAsync(session))
            .IsEqualTo("1 New 101, 2 New 102, 3 New 103, 4 New 30, 5 New 20");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_delete_sees_its_own_table_as_it_was_before(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.DeleteNeighbours(1)).IsEqualTo(3);
        await Assert.That(await LeftAsync(session)).IsEqualTo("4 New 30, 5 New 20");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_bounded_update_chooses_among_the_rows_that_pass(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.CancelLastEmpty(1, 1)).IsEquivalentTo([4]);
        await Assert.That(await session.CancelLastEmpty(1, 9)).IsEquivalentTo([3, 4]);

        await Assert
            .That(await LeftAsync(session))
            .IsEqualTo("1 New 10, 2 New 10, 3 Cancelled 20, 4 Cancelled 30, 5 New 20");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_negative_page_inside_is_refused_before_anything_is_deleted(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert
            .That(async () => await session.DeleteFilledAmong(-1))
            .Throws<ArgumentOutOfRangeException>();

        await Assert.That(await LeftAsync(session)).IsEqualTo(Untouched);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_a_command_before_gave_is_read_inside_the_query(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.DeleteEmptyAfterAdding(9, 4)).IsEqualTo(4);
        await Assert.That(await LeftAsync(session)).IsEqualTo("4 New 30");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_query_reads_a_collection_of_the_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddCrate(1);
        await session.AddCrate(2);
        await session.AddCrate(3);
        await session.AddSlot(1, 1, true);
        await session.AddSlot(2, 1, true);
        await session.AddSlot(3, 2, true);
        await session.AddSlot(4, 2, false);

        await Assert.That(await session.FillCrates()).IsEqualTo(1);
        await Assert.That(await session.DeleteCratesWithoutSlots()).IsEqualTo(1);
        var left = await session.CratesLeft();

        await Assert
            .That(string.Join(", ", left.Select(x => $"{x.Id} {x.Full}")))
            .IsEqualTo("1 True, 2 False");
    }

    private static async Task<ISession> SeededAsync(ProviderHarness harness)
    {
        var session = await harness.Factory.OpenSessionAsync();

        await session.AddDigest(1, "Open");
        await session.AddDigest(2, "Closed");
        await session.AddBatch(1, 1, 10, 1);
        await session.AddBatch(2, 1, 10, 2);
        await session.AddBatch(3, 1, 20, null);
        await session.AddBatch(4, 1, 30, null);
        await session.AddBatch(5, 2, 20, null);
        await session.AddBatchItem(1, 1, true);
        await session.AddBatchItem(2, 1, false);
        await session.AddBatchItem(3, 2, true);

        return session;
    }

    private static async Task<string> LeftAsync(ISession session)
    {
        var left = await session.BatchesLeft();

        return string.Join(", ", left.Select(x => $"{x.Id} {x.Status} {x.Region}"));
    }
}
