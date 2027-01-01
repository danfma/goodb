using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.NullBranches;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 113: what a <c>? :</c> with a <c>null</c> gives wherever a value is computed, on both databases.</summary>
public sealed class NullBranchConformanceTests
{
    private const string Document = """{"a":1}""";

    private static readonly DateTime Instant = new(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);
    private static readonly DateTime Wall = new(2026, 3, 4, 5, 6, 7, DateTimeKind.Unspecified);
    private static readonly DateOnly Day = new(2026, 3, 4);
    private static readonly TimeOnly Hour = new(5, 6, 7);
    private static readonly Guid Token = new("0f8fad5b-d9cb-469f-a165-70867728950e");

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_member_of_every_type_is_the_other_branch(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddSample(
            1,
            "t",
            "c",
            'a',
            2,
            3,
            4,
            5L,
            1.5f,
            2.5d,
            9.5m,
            true,
            Token,
            Instant,
            Wall,
            Day,
            Hour,
            Document,
            "[2]"
        );

        var kept = (await session.ChosenMembers(true)).Single();

        await Assert
            .That(
                (kept.Text, kept.Code, kept.Letter, kept.Tiny, kept.Small, kept.Whole, kept.Large)
            )
            .IsEqualTo(("t", "c", 'a', (byte)2, (short)3, 4, 5L));

        await Assert
            .That((kept.Single, kept.Real, kept.Price, kept.Flag, kept.Token))
            .IsEqualTo((1.5f, 2.5d, 9.5m, true, Token));

        await Assert
            .That((kept.Instant, kept.Wall, kept.Day, kept.Hour))
            .IsEqualTo((Instant, Wall, Day, Hour));

        await Assert.That(kept.Document!.Replace(" ", string.Empty)).IsEqualTo(Document);
        await Assert.That(kept.Exact).IsEqualTo("[2]");

        var missing = (await session.ChosenMembers(false)).Single();

        await Assert
            .That(missing)
            .IsEqualTo(
                new ChosenMembersResult(
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null
                )
            );
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_parameter_of_every_type_is_the_other_branch_of_nested_ones(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var kept = await Chosen(session, keep: true, also: true);

        await Assert
            .That(
                (kept.Text, kept.Code, kept.Letter, kept.Tiny, kept.Small, kept.Whole, kept.Large)
            )
            .IsEqualTo(("t", "c", 'a', (byte)2, (short)3, 4, 5L));

        await Assert
            .That((kept.Single, kept.Real, kept.Price, kept.Flag, kept.Token))
            .IsEqualTo((1.5f, 2.5d, 9.5m, true, Token));

        await Assert
            .That((kept.Instant, kept.Wall, kept.Day, kept.Hour))
            .IsEqualTo((Instant, Wall, Day, Hour));

        await Assert.That(kept.Document!.Replace(" ", string.Empty)).IsEqualTo(Document);
        await Assert.That(kept.Exact).IsEqualTo("[2]");

        foreach (var (keep, also) in new[] { (true, false), (false, true) })
        {
            var missing = await Chosen(session, keep, also);

            await Assert.That((missing.Text, missing.Whole, missing.Price)).IsEqualTo(default);
            await Assert.That((missing.Token, missing.Instant, missing.Day)).IsEqualTo(default);
            await Assert.That(missing.Document).IsNull();
            await Assert.That(missing.Exact).IsNull();
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_literal_is_the_other_branch(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var kept = await session.ChosenLiterals(true);
        var other = await session.ChosenLiterals(false);

        await Assert
            .That((kept.Word, kept.Whole, (double?)kept.Price, kept.Chained))
            .IsEqualTo(("x", 5, null, null));

        await Assert
            .That((other.Word, other.Whole, (double?)other.Price, other.Chained))
            .IsEqualTo((null, null, 1.5d, 7));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_body_of_a_function_gives_it(string provider)
    {
        await using var harness = await SoldAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var rows = await session.OfFunctions(true, "g");

        await Assert
            .That(rows.Select(x => x.Due))
            .IsEquivalentTo(
                new DateTime?[] { At(10), null, At(5) },
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );

        await Assert.That(rows.Select(x => x.Price).SequenceEqual([1.5m, 2.5m, null])).IsTrue();
        await Assert.That(rows.Select(x => x.Next).SequenceEqual([6, 7, null])).IsTrue();
        await Assert.That(rows.Select(x => x.Given).SequenceEqual(["g", "g", "g"])).IsTrue();
        await Assert.That(rows.Select(x => x.Ends).SequenceEqual([At(10), At(7), At(5)])).IsTrue();

        var dropped = await session.OfFunctions(false, "g");

        await Assert.That(dropped.All(x => x.Price is null && x.Given is null)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_is_computed_from_it_is_missing_with_it(string provider)
    {
        await using var harness = await SoldAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var rows = await session.ComputedOver();

        await Assert.That(rows.Select(x => x.Weight).SequenceEqual([5, 6, null])).IsTrue();
        await Assert.That(rows.Select(x => x.Large).SequenceEqual([50L, 60L, 7L])).IsTrue();
        await Assert.That(rows.Select(x => x.More).SequenceEqual([6, 7, null])).IsTrue();
        await Assert.That(rows.Select(x => x.OrZero).SequenceEqual([5, 6, 0])).IsTrue();

        await Assert
            .That(rows.Select(x => x.IsFive).SequenceEqual(new bool?[] { true, false, null }))
            .IsTrue();

        await Assert.That(rows.Select(x => x.Text).SequenceEqual(["note: n", null, null])).IsTrue();
        await Assert.That(rows.Select(x => x.Size).SequenceEqual([4, 6, null])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_condition_that_is_missing_keeps_no_row(string provider)
    {
        await using var harness = await SoldAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That((await session.ByWeight(true, 6)).Select(x => x.Id).SequenceEqual([2]))
            .IsTrue();

        await Assert.That(await session.ByWeight(false, 6)).IsEmpty();

        await Assert
            .That((await session.ByState(true)).Select(x => x.Id).SequenceEqual([2]))
            .IsTrue();

        await Assert.That(await session.ByState(false)).IsEmpty();

        await Assert
            .That((await session.ByCondition()).Select(x => x.Id).SequenceEqual([1]))
            .IsTrue();

        await Assert
            .That((await session.ByNoCondition()).Select(x => x.Id).SequenceEqual([3]))
            .IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_missing_key_is_first_ascending_and_last_descending(string provider)
    {
        await using var harness = await SoldAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That((await session.ByDue()).Select(x => x.Id).SequenceEqual([2, 3, 1]))
            .IsTrue();

        await Assert
            .That((await session.ByDueDescending(3)).Select(x => x.Id).SequenceEqual([1, 3, 2]))
            .IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task It_groups_and_aggregates_as_an_optional_member_does(string provider)
    {
        await using var harness = await SoldAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var groups = await session.Grouped(true);

        await Assert
            .That(
                groups.Select(x => (x.State, x.Tickets)).SequenceEqual([("Closed", 1), ("Open", 2)])
            )
            .IsTrue();

        await Assert.That(groups.Select(x => (int)x.Total).SequenceEqual([6, 5])).IsTrue();

        var one = (await session.Grouped(false)).Single();

        await Assert.That((one.State, (int)one.Total, one.Tickets)).IsEqualTo((null, 11, 3));

        await Assert
            .That(
                (await session.DistinctStates())
                    .Select(x => x.State)
                    .ToHashSet()
                    .SetEquals(["Open", "Closed", null])
            )
            .IsTrue();

        await Assert
            .That((await session.FirstOfEach()).Select(x => x.Id).Order().SequenceEqual([1, 2, 3]))
            .IsTrue();

        var sums = await session.Sums(true);
        var none = await session.Sums(false);

        await Assert.That(((int)sums.Urgent, sums.Kept, sums.AnyKept)).IsEqualTo((11, 3.5m, true));
        await Assert.That(((int)none.Urgent, none.Kept, none.AnyKept)).IsEqualTo((11, null, false));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Queries_that_are_joined_and_a_view_select_it(string provider)
    {
        await using var harness = await SoldAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(
                (await session.Combined(true, 8m))
                    .Select(x => x.Price)
                    .SequenceEqual([1.5m, 2.5m, null, 8m, 8m, 8m])
            )
            .IsTrue();

        await Assert
            .That((await session.Combined(false, 8m)).Skip(3).All(x => x.Price is null))
            .IsTrue();

        var open = await session.OpenTickets();

        await Assert.That(open.Select(x => x.Due).SequenceEqual([At(10), null, At(5)])).IsTrue();
        await Assert.That(open.Select(x => x.Price).SequenceEqual([null, null, 3.5m])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_mutation_computes_with_it(string provider)
    {
        await using var harness = await SoldAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.NoteOr(1, true, "kept");
        await session.NoteOr(2, false, "kept");
        await session.FillNote(3, false, "filled");

        await Assert
            .That((await session.Notes()).Select(x => x.Note).SequenceEqual(["kept", "none", null]))
            .IsTrue();

        await session.FillNote(3, true, "filled");

        await Assert
            .That(
                (await session.Notes())
                    .Select(x => x.Note)
                    .SequenceEqual(["kept", "none", "filled"])
            )
            .IsTrue();

        await Assert.That(await session.DropWeight(false, 5)).IsEqualTo(0);
        await Assert.That(await session.DropWeight(true, 5)).IsEqualTo(1);
    }

    private static DateTime At(int day) => new(2026, 1, day, 0, 0, 0, DateTimeKind.Utc);

    private static async Task<ChosenParametersResult> Chosen(ISession session, bool keep, bool also)
    {
        return await session.ChosenParameters(
            keep,
            also,
            "t",
            "c",
            'a',
            2,
            3,
            4,
            5L,
            1.5f,
            2.5d,
            9.5m,
            true,
            Token,
            Instant,
            Wall,
            Day,
            Hour,
            Document,
            "[2]"
        );
    }

    private static async Task<ProviderHarness> SoldAsync(string provider)
    {
        var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddTicket(1, "Open", At(10), "n", 5, 50L, 1.5m, true);
        await session.AddTicket(2, "Closed", At(7), null, 6, 60L, 2.5m, true);
        await session.AddTicket(3, "Open", At(5), null, 7, 70L, 3.5m, false);

        return harness;
    }
}
