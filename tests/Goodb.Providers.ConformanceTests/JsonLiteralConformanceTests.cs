using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Documents;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A literal of a Json is compared as a parameter of the same text is (033): PostgreSQL compares documents, so the order
/// of keys and the spaces do not count, and SQLite compares the two texts.
/// </summary>
public sealed class JsonLiteralConformanceTests
{
    private const string Exact = """{"a": 1, "b": [true, null]}""";
    private const string Reordered = """{"b": [true, null], "a": 1}""";
    private const string Spaced = " {  \"a\" : 1 ,\n\t\"b\" : [ true , null ] } ";
    private const string Escaped = """{"name": "say \"hi\" \u00e9"}""";
    private const string List = """[1, "two"]""";
    private const string Fallback = """{"b": 2, "a": 1}""";

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_literal_finds_what_a_parameter_of_the_same_text_finds(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await Seed(session);

        (string Name, IAsyncEnumerable<Paper> Literal, IAsyncEnumerable<Paper> Parameter)[] pairs =
        [
            ("==", session.PapersExactly(), session.PapersAre(Exact)),
            ("!=", session.PapersExactlyNot(), session.PapersAreNot(Exact)),
            ("== reordered", session.PapersReordered(), session.PapersAre(Reordered)),
            ("!= reordered", session.PapersReorderedNot(), session.PapersAreNot(Reordered)),
            ("== spaced", session.PapersSpaced(), session.PapersAre(Spaced)),
            ("!= spaced", session.PapersSpacedNot(), session.PapersAreNot(Spaced)),
            ("== escaped", session.PapersEscaped(), session.PapersAre(Escaped)),
            ("!= escaped", session.PapersEscapedNot(), session.PapersAreNot(Escaped)),
            ("in", session.PapersIn(), session.PapersInParameters(Reordered, List)),
            ("not in", session.PapersNotIn(), session.PapersNotInParameters(Reordered, List)),
            ("??", session.PapersSpareOr(), session.PapersSpareOrParameter(Reordered)),
            ("?:", session.PapersChosen(), session.PapersChosenParameters(Reordered, List)),
        ];

        var literals = new List<string>();
        var parameters = new List<string>();

        foreach (var (name, literal, parameter) in pairs)
        {
            literals.Add($"{name}: {await Ids(literal)}");
            parameters.Add($"{name}: {await Ids(parameter)}");
        }

        await Assert.That(string.Join('\n', literals)).IsEqualTo(string.Join('\n', parameters));

        await Assert
            .That(string.Join('\n', literals))
            .IsEqualTo(string.Join('\n', Expected(provider)));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_literal_is_stored_by_a_computed_value_and_a_default(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddPaper(1, Exact);

        var filled = await session.FillSpare(1);
        await session.AddComputedPaper(2);

        var first = await session.PaperById(1).ToListAsync();
        var second = await session.PaperById(2).ToListAsync();

        // jsonb writes a document back in its own form.
        var isPostgres = provider == "postgres";

        await Assert.That(filled).IsEqualTo(1);

        await Assert
            .That(first.Single().Spare)
            .IsEqualTo(isPostgres ? """{"a": 1, "b": 2}""" : Fallback);

        await Assert
            .That(second.Single().Body)
            .IsEqualTo(isPostgres ? """{"z": "x"}""" : """{ "z" : "x" }""");

        await Assert.That(second.Single().Stamp).IsEqualTo("""{"kind": "it's new"}""");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_literal_at_a_limit_of_a_number_is_compared(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddPaper(1, "1e131071");
        await session.AddPaper(2, "1e-16383");

        var largest = await Ids(session.PapersOfTheLargestNumber());
        var smallest = await Ids(session.PapersOfTheSmallestNumber());

        await Assert.That(largest).IsEqualTo("1");
        await Assert.That(smallest).IsEqualTo("2");
    }

    [Test]
    [Arguments("postgres", """{ "why":"it's a test", "banned":true }""", true)]
    [Arguments("sqlite", """{ "why":"it's a test", "banned":true }""", false)]
    [Arguments("postgres", """{"banned": true, "why": "it's a test"}""", true)]
    [Arguments("sqlite", """{"banned": true, "why": "it's a test"}""", true)]
    public async Task A_check_compares_as_a_query_does(string provider, string body, bool isRefused)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var refused = await Refuses(async () => await session.AddPaper(1, body));

        await Assert.That(refused).IsEqualTo(isRefused);
    }

    // PostgreSQL compares documents; SQLite compares texts, so another order or spacing is another value.
    private static string[] Expected(string provider) =>
        provider == "postgres"
            ?
            [
                "==: 1,2",
                "!=: 3,4",
                "== reordered: 1,2",
                "!= reordered: 3,4",
                "== spaced: 1,2",
                "!= spaced: 3,4",
                "== escaped: 4",
                "!= escaped: 1,2,3",
                "in: 1,2,3",
                "not in: 4",
                "??: 1,2,3",
                "?:: 1,3",
            ]
            :
            [
                "==: 1",
                "!=: 2,3,4",
                "== reordered: 2",
                "!= reordered: 1,3,4",
                "== spaced: ",
                "!= spaced: 1,2,3,4",
                "== escaped: 4",
                "!= escaped: 1,2,3",
                "in: 2,3",
                "not in: 1,4",
                "??: 2,3",
                "?:: 3",
            ];

    private static async Task Seed(ISession session)
    {
        await session.AddPaper(1, Exact);
        await session.AddPaper(2, Reordered);
        await session.AddSparedPaper(3, List, List);
        await session.AddSparedPaper(4, Escaped, "{}");
    }

    private static async Task<bool> Refuses(Func<Task> write)
    {
        try
        {
            await write();

            return false;
        }
        catch (System.Data.Common.DbException)
        {
            return true;
        }
    }

    private static async Task<string> Ids(IAsyncEnumerable<Paper> rows) =>
        string.Join(',', (await rows.ToListAsync()).Select(x => x.Id));
}
