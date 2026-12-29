using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Catalog;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary><c>in</c> and <c>not in</c> choose the same rows on every provider (016, FR-009).</summary>
public sealed class MembershipConformanceTests
{
    private static readonly SampleValues[] Rows =
    [
        SampleValues.Smallest,
        SampleValues.Largest,
        SampleValues.Precise,
        SampleValues.Bare,
    ];

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_list_parameter_matches_stored_values_of_every_type(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Holds(x => session.SamplesInString(x), values => values.Text);
        await Holds(x => session.SamplesInChar(x), values => values.Letter);
        await Holds(x => session.SamplesInByte(x), values => values.Tiny);
        await Holds(x => session.SamplesInShort(x), values => values.Small);
        await Holds(x => session.SamplesInInt(x), values => values.Whole);
        await Holds(x => session.SamplesInLong(x), values => values.Large);
        await Holds(x => session.SamplesInFloat(x), values => values.Single);
        await Holds(x => session.SamplesInDouble(x), values => values.Ratio);
        await Holds(x => session.SamplesInDecimal(x), values => values.Amount);
        await Holds(x => session.SamplesInBool(x), values => values.Flag);
        await Holds(x => session.SamplesInUuid(x), values => values.Code);
        await Holds(x => session.SamplesInDatetime(x), values => values.Moment);
        await Holds(x => session.SamplesInDate(x), values => values.Day);
        await Holds(x => session.SamplesInTime(x), values => values.Hour);
        await Holds(x => session.SamplesInJson(x), values => values.Document);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Empty_single_and_long_lists_need_no_other_statement(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);
        var all = Whole(Rows);
        var many = Enumerable.Range(0, 40_000).Append(int.MinValue).ToArray();

        await Expect(session.SamplesInInt([]), string.Empty);
        await Expect(session.SamplesNotInWhole([]), all);
        await Expect(session.SamplesInInt([2]), "2");
        await Expect(session.SamplesInInt(many), $"{int.MinValue},1,2");
        await Expect(session.SamplesNotInWhole(many), $"{int.MaxValue}");
        await Expect(session.SamplesMaybeIn(), all);
        await Expect(session.SamplesMaybeIn([]), string.Empty);
        await Expect(session.SamplesMaybeIn([1, 2]), "1,2");
        await Expect(session.SamplesInLiterals(), "2");
        await Expect(session.SamplesInNothing(), string.Empty);
        await Expect(session.SamplesNotInNothing(), all);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_empty_list_is_false_for_a_missing_value_as_for_a_present_one(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        // One row has the optional value, and the others do not.
        await session.GiveMaybeWhole(1);

        await session.FlagListedInNothing();
        await Answers(session, listed: false, flag: false);

        await session.FlagNotListedInNothing();
        await Answers(session, listed: false, flag: true);
    }

    private static async Task Answers(ISession session, bool listed, bool flag)
    {
        var found = await session.MaybeWholesInNothing().ToListAsync();

        await Assert.That(found.Count).IsEqualTo(Rows.Length);
        await Assert.That(found.All(x => x.Listed == listed)).IsTrue();
        await Assert.That(found.All(x => x.NotListed != listed)).IsTrue();
        await Assert.That(found.All(x => x.Flag == flag)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_null_in_a_list_matches_no_row_and_keeps_the_others(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);
        var one = Rows[0];

        await Expect(session.SamplesInString([null!, one.Text]), Whole([one]));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_list_is_matched_through_a_relationship(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await TicketBoard.SeedAsync(session);

        var tickets = session.TicketsOf(["ada", "nobody"], "urgent");

        await Assert
            .That(await TicketBoard.TitlesAsync(tickets))
            .IsEqualTo("d-annotated,e-quoted,urgent");
    }

    // A column holds a time to the microsecond, so a list has to ask for it at that precision too.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_time_of_a_list_is_compared_to_the_microsecond(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var batch = await CollectionConformanceTests.CreateBatch(session, "membership");
        var hour = new TimeOnly(new TimeOnly(12, 34, 56, 789).Ticks + 3);

        await CollectionConformanceTests.CreateBareSample(
            session,
            batch,
            SampleValues.Smallest with
            {
                Hour = hour,
            }
        );

        await Expect(session.SamplesInTime([hour]), $"{int.MinValue}");
    }

    private static async Task<ISession> SeededAsync(ProviderHarness harness)
    {
        var session = await harness.Factory.OpenSessionAsync();
        var batch = await CollectionConformanceTests.CreateBatch(session, "membership");

        foreach (var row in Rows)
        {
            await CollectionConformanceTests.CreateBareSample(session, batch, row);
        }

        return session;
    }

    // Asks for the values of two rows, one at a time and together, and expects exactly the rows that hold them.
    private static async Task Holds<T>(
        Func<IReadOnlyList<T>, IAsyncEnumerable<Sample>> query,
        Func<SampleValues, T> value
    )
    {
        foreach (var chosen in new[] { Rows[..2], Rows[2..], [Rows[1]] })
        {
            var wanted = chosen.Select(value).ToList();
            var expected = Rows.Where(x => wanted.Contains(value(x)));

            await Expect(query(wanted), Whole(expected));
        }
    }

    private static string Whole(IEnumerable<SampleValues> rows) =>
        string.Join(",", rows.Select(x => x.Whole).Order());

    private static async Task Expect(IAsyncEnumerable<Sample> samples, string whole)
    {
        var found = await samples.ToListAsync();

        await Assert.That(string.Join(",", found.Select(x => x.Whole))).IsEqualTo(whole);
    }
}
