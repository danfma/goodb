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

    private static async Task<string> Ids(IAsyncEnumerable<Phrase> phrases) =>
        string.Join(" ", (await phrases.ToListAsync()).Select(x => x.Id));
}
