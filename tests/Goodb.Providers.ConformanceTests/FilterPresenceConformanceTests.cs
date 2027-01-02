using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Shown;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// What the <c>where</c> of an <c>update</c> shows to be there is there in its <c>set</c>, and in its <c>returning</c> where
/// the <c>set</c> did not write it (#472).
/// </summary>
public sealed class FilterPresenceConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_parameter_is_written_where_it_has_a_value_and_no_row_is_without(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await Filled(harness);

        await Assert.That(await session.LowerTotal(9, null)).IsEmpty();
        await Assert.That(await Totals(session)).IsEqualTo("1 2 3");
        await Assert.That(await session.LowerTotal(9, 2.5m)).IsEquivalentTo([1, 2]);
        await Assert.That(await Totals(session)).IsEqualTo("2.5 2.5 3");

        // Only the 'set' reads it.
        await Assert.That(await session.PutLabel(1, null)).IsEqualTo(0);
        await Assert.That(await session.PutLabel(1, "one")).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_member_is_read_as_it_was_and_returned_as_it_was_left(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await Filled(harness);

        var labelled = await session.LabelByNick();

        await Assert
            .That(labelled.Select(x => $"{x.Id}:{x.Nick}").Order())
            .IsEquivalentTo(["1:ana", "3:eva"]);

        var taken = await session.TakeNick();

        await Assert
            .That(taken.Select(x => $"{x.Id}:{x.Label}:{x.Nick ?? "missing"}").Order())
            .IsEquivalentTo(["1:ana:missing", "3:eva:missing"]);

        await Assert.That(await session.TakeNick()).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_member_that_the_set_writes_may_be_missing_again(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await Filled(harness);

        var sizes = await session.SwapSizes();

        await Assert
            .That(sizes.Select(x => (x.Id, x.Size)).Order())
            .IsEquivalentTo([(1, (int?)11), (2, null)]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_reference_is_there_until_the_set_takes_it_away(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await Filled(harness);

        // The types are written, so that the build says whether each may be missing.
        EntryKey held = (await session.SizeByEntry()).Single().Entry;

        await Assert.That(held).IsEqualTo(new EntryKey(7));

        EntryKey? left = (await session.LeaveEntry()).Single().Entry;

        await Assert.That(left).IsNull();
        await Assert.That(await session.SizeByEntry()).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task One_value_says_whether_there_was_a_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await Filled(harness);

        await Assert.That(await session.NickOf(1)).IsEqualTo("ana");
        await Assert.That(await session.NickOf(2)).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task It_is_so_of_a_bounded_update_and_of_one_that_a_name_holds(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await Filled(harness);

        await Assert.That(await session.LabelFirst(null)).IsEmpty();

        var first = (await session.LabelFirst("one")).Single();
        var second = (await session.LabelFirst("one")).Single();

        await Assert.That($"{first.Nick} {first.Label}").IsEqualTo("ana one");
        await Assert.That($"{second.Nick} {second.Label}").IsEqualTo("eva one");

        await session.CopyNick(3, 2);

        var labels = await session.Tickets().Select(x => x.Label).ToArrayAsync();

        await Assert.That(string.Join(" ", labels)).IsEqualTo("one eva one");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_shown_nullable_parameter_in_a_shared_part_writes_no_row_when_missing(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await Filled(harness);

        var morning = new TimeOnly(9, 0);
        var late = new TimeOnly(10, 0);
        var shift1 = new ShiftKey(1, morning, 1);
        var shift2 = new ShiftKey(2, late, 2);

        await session.AddShift(1, morning, 1);
        await session.AddShift(2, late, 2);
        await session.AddAssignment(1, 1, morning, shift1);

        await Assert.That(await session.MoveAssignment(1, null, late, shift2)).IsEqualTo(0);
        await Assert.That(await session.MoveAssignment(1, 2, null, shift2)).IsEqualTo(0);
        await Assert.That(await session.MoveAssignmentInTenant(1, null, shift2)).IsEqualTo(0);

        await Assert
            .That(async () => await session.MoveAssignment(1, 1, late, shift2))
            .Throws<SharedPartMismatchException>();

        await Assert
            .That(async () => await session.MoveAssignmentInTenant(1, 1, shift2))
            .Throws<SharedPartMismatchException>();

        await Assert.That(await session.MoveAssignment(1, 2, late, shift2)).IsEqualTo(1);

        var saved = (await session.Assignments().ToArrayAsync()).Single();

        await Assert
            .That((saved.Id, saved.Tenant, saved.At, saved.Shift))
            .IsEqualTo((1, 2, late, shift2));
    }

    private static async Task<ISession> Filled(ProviderHarness harness)
    {
        var session = await harness.Factory.OpenSessionAsync();

        await session.AddEntry(
            7,
            "a",
            null,
            1,
            1m,
            DateTime.UnixEpoch,
            new DateTime(2026, 1, 1),
            new DateOnly(2026, 1, 1),
            new Dictionary<int, string>()
        );

        await session.AddTicket(1, 1m, "ana", 10, new EntryKey(7));
        await session.AddTicket(2, 2m, null, 20, null);
        await session.AddTicket(3, 3m, "eva", null, null);

        return session;
    }

    private static async Task<string> Totals(ISession session) =>
        string.Join(
            " ",
            await session
                .Tickets()
                .Select(x => x.Total.ToString("0.#", CultureInfo.InvariantCulture))
                .ToArrayAsync()
        );
}
