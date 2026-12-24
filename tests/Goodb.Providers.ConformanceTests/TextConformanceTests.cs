using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Library;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Text matching takes its argument literally and is case-sensitive on both databases (025).</summary>
public sealed class TextConformanceTests
{
    // Inserted with the ids 1, 2, 3...
    private static readonly string[] Titles =
    [
        "Abc",
        "abc",
        "100% sure",
        "a_b",
        "it's *?[x]",
        "",
        "  padded\t ",
        "Ann Lee!",
        "Éclair 😀",
    ];

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Contains_starts_and_ends_take_their_argument_literally(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        await Expect(session.TitlesContaining("bc"), "1,2");
        await Expect(session.TitlesContaining("B"), "");
        await Expect(session.TitlesContaining("%"), "3");
        await Expect(session.TitlesContaining("_"), "4");
        await Expect(session.TitlesContaining("*?["), "5");
        await Expect(session.TitlesContaining(""), "1,2,3,4,5,6,7,8,9");
        await Expect(session.TitlesNotContaining("b"), "3,5,6,7,8,9");
        await Expect(session.TitlesNotContaining(""), "");
        await Expect(session.TitlesStarting("Ab"), "1");
        await Expect(session.TitlesStarting("a_"), "4");
        await Expect(session.TitlesStarting(""), "1,2,3,4,5,6,7,8,9");
        await Expect(session.TitlesEnding("bc"), "1,2");
        await Expect(session.TitlesEnding("Abc"), "1");
        await Expect(session.TitlesEnding("xAbc"), "");
        await Expect(session.TitlesEnding("😀"), "9");
        await Expect(session.TitlesEnding(""), "1,2,3,4,5,6,7,8,9");
        await Expect(session.TitlesHoldingInitial('%'), "3");
        await Expect(session.TitlesHoldingInitial(' '), "3,5,7,8,9");
        await Expect(session.TitlesHoldingAuthor(), "8");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_missing_text_matches_nothing_not_even_the_empty_text(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);
        await session.DescribeBook(2, "Second", 5, 1);
        await session.DescribeBook(3, "", 7, 1);

        await Expect(session.SubtitlesContaining(""), "2,3");
        await Expect(session.SubtitlesContaining("con"), "2");
        await Expect(session.SubtitlesEndingEmpty(), "2,3");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Like_is_case_sensitive_and_escapes_its_wildcards(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        await Expect(session.TitlesLikePrefix(), "1");
        await Expect(session.TitlesLikeOne(), "1,2,3,4");
        await Expect(session.TitlesLikeGlobCharacters(), "5");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Case_length_trim_and_concatenation_agree(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        await Expect(session.TitlesByCase("abc", "100% SURE"), "1,2,3");

        // Both count code points: the emoji is one.
        await Expect(session.TitlesOfLength(8), "8,9");
        await Expect(session.TitlesOfLength(0), "6");
        await Expect(session.TitlesTrimmedTo("padded"), "7");
        await Expect(session.TitlesJoined("A-Abc"), "1");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_choice_computes_the_branch_it_takes(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);
        await session.DescribeBook(1, "First", 500, 1);

        await Expect(session.ChosenOver(400, true), "");
        await Expect(session.ChosenOver(400, false), "1");
        await Expect(session.ChosenOver(89, true), "9");
    }

    [Test]
    public async Task A_composition_computes_the_same_values_on_both()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.AddAuthor(1, "Ann");
            await session.AddAuthor(2, "Bo");
            await session.AddBook(1, "one", 'o', 101, 1.5m, 1);
            await session.AddBook(2, "two", 't', 7, 10m, 2);
            await session.DescribeBook(1, "first", 9, 2);

            var facts = await session.BookFacts().ToListAsync();

            return
            [
                .. facts.Select(x =>
                    FormattableString.Invariant(
                        $"{x.Label}|{x.Heading}|{x.Size}|{x.Total}|{x.Known}|{x.Cost:0.############}|{x.Share:0.############}|{x.Mixed:0.############}|{x.Half}|{x.Exact}|{x.Letters}|{x.Shouting}|{x.Big}|{x.EditorName}"
                    )
                ),
            ];
        });

        string[] expected =
        [
            "one by Ann|first|long|110|9|151.5|0.5|1.5|50|50.5|5|ONE|True|Bo",
            "two by Bo|two|short||7|70|3.333333333333|7|3|3.5||TWO|False|none",
        ];

        await Assert.That(string.Join("\n", postgres)).IsEqualTo(string.Join("\n", expected));
        await Assert.That(string.Join("\n", sqlite)).IsEqualTo(string.Join("\n", expected));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_computed_key_sorts_as_linq_does(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedOrderAsync(session);

        await Expect(session.ByPagesTimesPrice(), "3,5,1,4,2");
        await Expect(session.ByTotalAscending(), "2,4,3,1,5");
        await Expect(session.ByTotalDescending(), "5,1,3,2,4");
        await Expect(session.ByEditorName(), "2,4,5,1,3");
        await Expect(session.ByAuthorNameLength(), "1,3,5,2,4");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_page_sorted_through_an_optional_reference_is_in_order(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedOrderAsync(session);
        await session.AddNote(1, "n1", 5);
        await session.AddNote(2, "n2", 5);
        await session.AddNote(3, "n3", 3);

        var ascending = await session.PageByEditorName(1, 3).ToListAsync();
        await Assert.That(Join(ascending.Select(x => x.Id))).IsEqualTo("4,5,1");
        await Assert.That(Join(ascending.Select(x => x.Notes.Count))).IsEqualTo("0,2,0");

        var descending = await session.PageByEditorNameDescending(take: 3).ToListAsync();
        await Assert.That(Join(descending.Select(x => x.Id))).IsEqualTo("3,1,5");

        var ofOneAuthor = await session
            .PageByEditorNameDescending(take: 3, author: "Bo")
            .ToListAsync();

        await Assert.That(Join(ofOneAuthor.Select(x => x.Id))).IsEqualTo("2,4");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Text_takes_part_in_writes(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        await Assert.That(await session.Annotate(1, " (2)")).IsEqualTo(1);
        await Assert.That(await session.Annotate(1, " (2)")).IsEqualTo(0);
        await Expect(session.TitlesContaining("(2)"), "1");
        await Expect(session.SubtitlesContaining("Abc"), "1");
        await Assert.That(await session.DropShort(4)).IsEqualTo(3);
    }

    private static async Task SeedAsync(ISession session)
    {
        await session.AddAuthor(1, "Ann Lee");

        for (var i = 0; i < Titles.Length; i++)
        {
            var title = Titles[i];
            var initial = title.Length == 0 ? '?' : title[0];

            await session.AddBook(
                i + 1,
                title,
                char.IsSurrogate(initial) ? '?' : initial,
                10 * (i + 1),
                1m,
                1
            );
        }
    }

    // Editors: 1 is "Cy", 2 has none, 3 is "Di", 4 has none, 5 is "Al". Extra pages: 2 and 4 have none.
    private static async Task SeedOrderAsync(ISession session)
    {
        await session.AddAuthor(1, "Annie");
        await session.AddAuthor(2, "Bo");
        await session.AddAuthor(3, "Cy");
        await session.AddAuthor(4, "Di");
        await session.AddAuthor(5, "Al");

        await session.AddBook(1, "b", 'b', 10, 3m, 1);
        await session.AddBook(2, "a", 'a', 5, 1m, 2);
        await session.AddBook(3, "C", 'C', 20, 5m, 1);
        await session.AddBook(4, "d", 'd', 2, 9m, 2);
        await session.AddBook(5, "e", 'e', 40, 2m, 1);

        await session.DescribeBook(1, "s", 30, 3);
        await session.DescribeBook(3, "s", 5, 4);
        await session.DescribeBook(5, "s", 1, 5);
    }

    private static async Task Expect(IAsyncEnumerable<Book> books, string ids) =>
        await Assert.That(Join((await books.ToListAsync()).Select(x => x.Id))).IsEqualTo(ids);

    private static string Join(IEnumerable<int> values) => string.Join(",", values);
}
