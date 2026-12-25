using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Differential;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// What the differential tests of 025 found: each unit answers as the same expression does in C#, on PostgreSQL and
/// on SQLite.
/// </summary>
public sealed class DifferentialConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_statement_assembled_at_run_time_binds_as_its_dialect_is_written(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddPhrase(1, "bc");
        await session.AddPhrase(2, "zz");

        await Assert.That(await Ids(session.PhrasesEnding("abc"))).IsEqualTo("1");
        await Assert.That(await Ids(session.PhrasesEnding("abc", id: 1))).IsEqualTo("1");
        await Assert.That(await Ids(session.PhrasesEnding("abc", id: 2))).IsEqualTo("");
        await Assert.That(await Ids(session.PhrasesEndingLiteral())).IsEqualTo("1");
        await Assert.That(await Ids(session.PhrasesWithSuffix("abc", "bc"))).IsEqualTo("1 2");
        await Assert.That(await Ids(session.PhrasesWithSuffix("abc", "ab", id: 2))).IsEqualTo("");

        var endings = await session.PhraseEndings("abc", count: 2).ToListAsync();

        await Assert
            .That(string.Join(" ", endings.Select(x => $"{x.Id}:{x.Ends}")))
            .IsEqualTo("1:True 2:False");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_text_compares_as_text_around_a_decimal_comparison(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        string[] codes = ["1.0", "1.00", "10", "9", "-x"];

        for (var i = 0; i < codes.Length; i++)
        {
            await session.AddCode(i + 1, 1m, codes[i]);
        }

        await Assert.That(await Ids(session.CodesPicked("1"))).IsEqualTo("");
        await Assert.That(await Ids(session.CodesInPickedOrder())).IsEqualTo("5 1 2 3 4");
        await Assert.That(await Ids(session.CodesPickedOnTheRight("1"))).IsEqualTo("");
        await Assert.That(await Ids(session.CodesPickedInLiterals())).IsEqualTo("4");
        await Assert.That(await Ids(session.CodesPickedIn(["1", "10"]))).IsEqualTo("3");
        await Assert.That(await Ids(session.CodesPickedByListedPrice("1"))).IsEqualTo("");
        await Assert.That(await Ids(session.CodesJoined("1"))).IsEqualTo("");
        await Assert.That(await Ids(session.CodesPricedAndNamed("9"))).IsEqualTo("1 2 3 4 5");

        var flags = await session.CodeFlags("1.0").ToListAsync();

        await Assert
            .That(string.Join(" ", flags.Select(x => $"{x.Id}:{x.Same}:{x.Cheap}")))
            .IsEqualTo("1:True:True 2:False:True 3:False:True 4:False:True 5:False:True");

        await Assert.That(await session.RenamePicked("1", "gone")).IsEqualTo(0);
        await Assert.That(await session.RenamePicked("9", "nine")).IsEqualTo(1);
        await Assert.That(await session.DeletePicked("1")).IsEqualTo(0);
        await Assert.That(await session.DeletePicked("nine")).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_computed_decimal_orders_by_value_at_any_size(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddMagnitude(1, -decimal.MaxValue, 1m);
        await session.AddMagnitude(2, decimal.MaxValue, 70000000000000000000000000000m);
        await session.AddMagnitude(3, 8000000000000000000000000000m, 1m);

        await Assert.That(await Ids(session.TenfoldNegative())).IsEqualTo("1");
        await Assert.That(await Ids(session.TenfoldBelow())).IsEqualTo("1 2");
        await Assert.That(await Ids(session.InTenfoldOrder())).IsEqualTo("1 3 2");
        await Assert.That(await session.DeleteTenfoldNegative()).IsEqualTo(1);

        await session.AddMagnitude(
            4,
            0.1000000000000000000000000001m,
            0.1000000000000000000000000002m
        );
        await session.AddMagnitude(
            5,
            0.1000000000000000000000000002m,
            0.1000000000000000000000000001m
        );

        await Assert.That(await Ids(session.SquaresApart())).IsEqualTo("4");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_whole_number_compares_with_a_decimal_exactly(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        const decimal barelyOne = 1.0000000000000000001m;
        await session.AddTally(1, 1, barelyOne);
        await session.AddTally(2, 2, 2m);

        await Assert.That(await Ids(session.TalliesEqual())).IsEqualTo("2");
        await Assert.That(await Ids(session.TalliesAbove())).IsEqualTo("1");
        await Assert.That(await Ids(session.TalliesOf(barelyOne))).IsEqualTo("");
        await Assert.That(await Ids(session.TalliesOf(2.0m))).IsEqualTo("2");
        await Assert.That(await Ids(session.TalliesNotOf(barelyOne))).IsEqualTo("1 2");
        await Assert.That(await Ids(session.TalliesBelow(barelyOne))).IsEqualTo("1");
        await Assert.That(await Ids(session.ShortAndLongTalliesOf(barelyOne))).IsEqualTo("");
        await Assert.That(await Ids(session.ShortAndLongTalliesOf(1m))).IsEqualTo("1 2");
        await Assert.That(await Ids(session.TalliesIn([barelyOne, 2m]))).IsEqualTo("2");
        await Assert.That(await Ids(session.TalliesIn([]))).IsEqualTo("");
        await Assert.That(await Ids(session.TalliesOutside([barelyOne, 2m]))).IsEqualTo("1");
        await Assert.That(await Ids(session.TalliesOfOptional([1m, 2m]))).IsEqualTo("1 2");
        await Assert.That(await Ids(session.TalliesOfOptional([1m, 2m], x: 2m))).IsEqualTo("2");

        await Assert.That(await Ids(session.TalliesOfOptional([1m], x: barelyOne))).IsEqualTo("");

        var flags = await session.TallyFlags(barelyOne).ToListAsync();

        await Assert
            .That(string.Join(" ", flags.Select(x => $"{x.Id}:{x.IsIt}:{x.IsOne}:{x.Unlike}")))
            .IsEqualTo("1:False:False:True 2:False:True:True");

        await Assert.That(await session.RaiseTallies(barelyOne)).IsEqualTo(0);
        await Assert.That(await session.DeleteTallies(barelyOne)).IsEqualTo(0);
        await Assert.That(await session.DeleteTallies(1m)).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_constraint_compares_a_whole_number_with_a_decimal_exactly(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddQuota(1, 1, 1.0000000000000000001m, 2, 4, 1);
        await session.AddQuota(2, 1, 2m, 2, 4, 3);

        await Refused(() => session.AddQuota(3, 1, 1m, 2, 4, 1));
        await Refused(() => session.AddQuota(4, 1, 2m, 1, 4, 1));
        await Refused(() => session.AddQuota(5, 1, 2m, 2, 5, 1));
        await Refused(() => session.AddQuota(6, 1, 2m, 2, 4, 0));
        await Refused(() => session.AddQuota(7, 1, 2m, 2, 4, 4));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_whole_number_is_converted_to_the_real_number_it_is_compared_with(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        // Neither 2^24 + 1 as a float nor 2^53 + 1 as a double is itself.
        const int pastFloat = 16_777_217;
        const long pastDouble = 9_007_199_254_740_993;
        await session.AddGauge(1, pastFloat, pastDouble, 16_777_216f, 9_007_199_254_740_992d);
        await session.AddGauge(2, 3, 3, 3f, 3d);

        await Assert.That(await Ids(session.GaugesLongIs(9_007_199_254_740_992d))).IsEqualTo("1");
        await Assert.That(await Ids(session.GaugesDoubleIs(pastDouble))).IsEqualTo("1");
        await Assert.That(await Ids(session.GaugesLongIsDouble())).IsEqualTo("1 2");
        await Assert.That(await Ids(session.GaugesIntIsFloat())).IsEqualTo("1 2");
        await Assert.That(await Ids(session.GaugesIntIs(16_777_216f))).IsEqualTo("1");
        await Assert.That(await Ids(session.GaugesFloatIs(pastFloat))).IsEqualTo("1");
        await Assert
            .That(await Ids(session.GaugesLongIsFloat(9_007_199_254_740_992f)))
            .IsEqualTo("1");
        await Assert.That(await Ids(session.GaugesLongIn([9_007_199_254_740_992d]))).IsEqualTo("1");
        await Assert.That(await Ids(session.GaugesIntIn([16_777_216f, 3f]))).IsEqualTo("1 2");
        await Assert.That(await Ids(session.GaugesFloatIn([pastFloat]))).IsEqualTo("1");
        await Assert.That(await Ids(session.GaugesDoubleIn([pastDouble]))).IsEqualTo("1");
        await Assert.That(await Ids(session.GaugesChosenIs(16_777_216f))).IsEqualTo("1");

        await session.AddBound(1, pastFloat, 16_777_216f, pastDouble, 9_007_199_254_740_992d);
        await Refused(() => session.AddBound(2, 3, 4f, 3, 3d));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_literal_with_a_fraction_alone_is_a_double(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddGauge(1, 1, 1, 1f, 1d);

        var row = (await session.GaugeLiterals().ToListAsync())[0];

        // These lines compile only when the members have the types C# gives the literals.
        double alone = row.Alone;
        double computed = row.Computed;
        double chosen = row.Chosen;
        int whole = row.Whole;

        await Assert.That(row.Alone.GetType()).IsEqualTo(typeof(double));
        await Assert.That((alone, computed, chosen, whole)).IsEqualTo((0.1, 0.1, 0.5, 1));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_concatenation_is_compared_with_a_char(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddPhrase(1, "bc");

        // "abbc" is not "x", and "x" is less than "xxbc".
        await Assert.That(await Ids(session.PhrasesJoinedTo('x'))).IsEqualTo("1");
        await Assert.That(await Ids(session.PhrasesJoinedTo('z'))).IsEqualTo("");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_empty_list_test_is_a_sort_key(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddPhrase(1, "a");
        await session.AddPhrase(2, "b");

        await Assert.That(await Ids(session.PhrasesKeyedByNothing())).IsEqualTo("2 1");
        await Assert.That(await Ids(session.PhrasesKeyedByEverything(1))).IsEqualTo("1");
        await Assert
            .That((await session.PhrasesKeyedByNothingAlone().ToListAsync()).Count)
            .IsEqualTo(2);
    }

    private static async Task<string> Ids(IAsyncEnumerable<Gauge> gauges) =>
        string.Join(" ", (await gauges.ToListAsync()).Select(x => x.Id));

    private static async Task Refused<T>(Func<ValueTask<T>> write) =>
        await Assert.That(async () => await write()).ThrowsException();

    private static async Task<string> Ids(IAsyncEnumerable<Tally> tallies) =>
        string.Join(" ", (await tallies.ToListAsync()).Select(x => x.Id));

    private static async Task<string> Ids(IAsyncEnumerable<Magnitude> magnitudes) =>
        string.Join(" ", (await magnitudes.ToListAsync()).Select(x => x.Id));

    private static async Task<string> Ids(IAsyncEnumerable<Ticketing> codes) =>
        string.Join(" ", (await codes.ToListAsync()).Select(x => x.Id));

    private static async Task<string> Ids(IAsyncEnumerable<Phrase> phrases) =>
        string.Join(" ", (await phrases.ToListAsync()).Select(x => x.Id));
}
