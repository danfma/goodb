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

    private static async Task<string> Ids(IAsyncEnumerable<Ticketing> codes) =>
        string.Join(" ", (await codes.ToListAsync()).Select(x => x.Id));

    private static async Task<string> Ids(IAsyncEnumerable<Phrase> phrases) =>
        string.Join(" ", (await phrases.ToListAsync()).Select(x => x.Id));
}
