using Goodb.Providers.ConformanceTests.Schema.Differential;
using Goodb.Providers.ConformanceTests.Schema.Library;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// <c>EndsWith</c> answers as <see cref="string.EndsWith(string, StringComparison)"/> with an ordinal comparison does,
/// on both databases, also nested in itself.
/// </summary>
public sealed class SuffixConformanceTests
{
    private const int Levels = 12;

    // Wildcards and escapes of LIKE and GLOB, the empty text, case, marks that combine, and pairs of surrogates.
    private static readonly string[] Texts =
    [
        "",
        "c",
        "C",
        "abc",
        "aBC",
        "%",
        "a%",
        "_",
        "a_",
        "\\",
        "a\\",
        "\\%",
        "*",
        "?",
        "[x]",
        "it's",
        "'",
        " ",
        "a ",
        "e\u0301",
        "\u0301",
        "é",
        "😀",
        "x😀",
        "İ",
        "ß",
        "line\nbreak",
        "break",
        "c\n",
    ];

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Every_text_ends_with_what_it_does_in_csharp(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        for (var i = 0; i < Texts.Length; i++)
        {
            await session.AddPhrase(i, Texts[i]);
        }

        foreach (var whole in Texts)
        {
            var found = await session.PhraseEndings(whole).ToListAsync();

            var expected = Texts.Select(
                (x, i) => $"{i}:{whole.EndsWith(x, StringComparison.Ordinal)}"
            );

            await Assert
                .That(string.Join(" ", found.Select(x => $"{x.Id}:{x.Ends}")))
                .IsEqualTo(string.Join(" ", expected));
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_missing_text_or_argument_is_neither_a_suffix_nor_not_one(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddAuthor(1, "Ann");
        await session.AddBook(1, "abc", 'a', 1, 1m, 1);
        await session.AddBook(2, "two", 't', 1, 1m, 1);
        await session.AddBook(3, "none", 'n', 1, 1m, 1);
        await session.DescribeBook(1, "bc", 1, 1);
        await session.DescribeBook(2, "x", 1, 1);

        await Assert.That(await Ids(session.TitlesEndingWithSubtitle())).IsEqualTo("1");
        await Assert.That(await Ids(session.TitlesNotEndingWithSubtitle())).IsEqualTo("2");
        await Assert.That(await Ids(session.SubtitlesNotEnding("c"))).IsEqualTo("2");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_suffix_nested_twelve_deep_answers_as_in_csharp(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var texts = new[] { "c", "abc", "z", "", "cz", "C" };

        for (var i = 0; i < texts.Length; i++)
        {
            await session.AddCounted(i + 1, texts[i], 0, 0m);
        }

        foreach (var other in new[] { "c", "z", "", "q" })
        {
            var found = await session.NestedEndings(other).ToListAsync();

            var expected = texts.Select(
                (x, i) => $"{i + 1}:{InArgument(x, other)}:{InText(x, other)}"
            );

            await Assert
                .That(string.Join(" ", found.Select(x => $"{x.Id}:{x.InArgument}:{x.InText}")))
                .IsEqualTo(string.Join(" ", expected));
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_whole_number_compared_with_a_nested_decimal_answers_as_in_csharp(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var rows = new (int N, decimal Price)[]
        {
            (0, 0m),
            (1, 1m),
            (1, 2m),
            (0, 5m),
            (5, 0m),
            (2, 2.5m),
        };

        for (var i = 0; i < rows.Length; i++)
        {
            await session.AddCounted(i + 1, "t", rows[i].N, rows[i].Price);
        }

        var expected = rows.Select((x, i) => (x, Id: i + 1)).Where(x => Counts(x.x.N, x.x.Price));

        await Assert
            .That(string.Join(" ", (await session.NestedCounts().ToListAsync()).Select(x => x.Id)))
            .IsEqualTo(string.Join(" ", expected.Select(x => x.Id)));
    }

    private static bool InArgument(string text, string other)
    {
        var ends = text.EndsWith(other, StringComparison.Ordinal);

        for (var i = 1; i < Levels; i++)
        {
            ends = text.EndsWith(ends ? "c" : "z", StringComparison.Ordinal);
        }

        return ends;
    }

    private static bool InText(string text, string other)
    {
        var ends = text.EndsWith(other, StringComparison.Ordinal);

        for (var i = 1; i < Levels; i++)
        {
            ends = (ends ? text : "z").EndsWith('c');
        }

        return ends;
    }

    private static bool Counts(int n, decimal price)
    {
        var equal = n == price;

        for (var i = 1; i < Levels; i++)
        {
            equal = n == (equal ? price : 0);
        }

        return equal;
    }

    private static async Task<string> Ids(IAsyncEnumerable<Schema.Library.Book> books) =>
        string.Join(" ", (await books.ToListAsync()).Select(x => x.Id));
}
