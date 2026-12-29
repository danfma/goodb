using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Library;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A parameter is written by its name alone, and a member through its alias.</summary>
public sealed class ParameterNameConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Each_value_of_an_assignment_list_ends_where_the_next_one_starts(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.ShelveOnOneLine(id: 1, title: " Ab ", count: 4, writer: 1, big: true);

        var pages = await session.ShelveOnLines(
            id: 2,
            title: "Cd",
            fallback: "Ef",
            count: 4,
            writer: 2
        );

        await Assert.That(pages).IsEqualTo(5);
        await Assert.That(await Row(session, 1)).IsEqualTo(" Ab | AB |40|3|8|1|1");
        await Assert.That(await Row(session, 2)).IsEqualTo("Cd|Ef|5|4|4|2|2");

        await Assert.That(await session.ReviseOnOneLine(1, " Gh ", 2, 2)).IsEqualTo(42);
        await Assert.That(await Row(session, 1)).IsEqualTo(" Gh |Gh|42|2|8|2|1");

        await Assert.That(await session.ReviseOnLines(2, "Ij", 3, 3)).IsEqualTo(1);
        await Assert.That(await Row(session, 2)).IsEqualTo("Cd|Ef|-3|4|12|2|3");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_name_alone_is_the_parameter_and_the_alias_reads_the_member(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.SetPages(1, 7)).IsEqualTo(7);
        await Assert.That(await session.AddPages(1, 7)).IsEqualTo(14);
        await Assert.That(await session.GainPages(1, 7)).IsEqualTo(21);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Words_of_the_language_name_parameters(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.ReorderBook(order: 2, by: 5, @from: 9)).IsEqualTo(25);
        await Assert
            .That(await Ids(session.BooksFrom(@from: 11, skip: 0, take: 5)))
            .IsEqualTo("2 3");

        await Assert
            .That(await Ids(session.BooksFrom(@from: 0, skip: 1, take: 1, order: 2)))
            .IsEqualTo("3");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_condition_written_with_its_alias_keeps_to_its_rows(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await Ids(session.BooksNamed(2))).IsEqualTo("2");
        await Assert.That(await session.BlankBook(2)).IsEqualTo(1);
        await Assert.That(await session.DropBook(2)).IsEqualTo(1);
        await Assert.That(await Ids(session.BooksNamed())).IsEqualTo("1 3");

        await Assert.That(await session.BlankAndDrop(1, 3)).IsEqualTo(1);
        await Assert.That(await Ids(session.BooksNamed())).IsEqualTo("1");

        await Assert.That(await session.DropAllOrOne(all: false, id: 9)).IsEqualTo(0);
        await Assert.That(await session.DropAllOrOne(all: true, id: 9)).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_negation_and_a_list_keep_to_their_rows(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.DropOtherBooks(2)).IsEqualTo(2);
        await Assert.That(await Ids(session.BooksNamed())).IsEqualTo("2");
        await Assert.That(await session.DropBooks([1, 3])).IsEqualTo(0);
        await Assert.That(await session.DropBooks([2])).IsEqualTo(1);
    }

    private static async Task<ISession> SeededAsync(ProviderHarness harness)
    {
        var session = await harness.Factory.OpenSessionAsync();
        await session.AddAuthor(1, "ada");

        foreach (var id in (int[])[1, 2, 3])
        {
            await session.AddBook(id, $"t{id}", 'x', id * 10, 1m, 1);
        }

        return session;
    }

    private static async Task<string> Ids(IAsyncEnumerable<Book> books)
    {
        var rows = await books.ToListAsync();

        return string.Join(" ", rows.Select(x => x.Id));
    }

    // Title, subtitle, pages, extra, price, author and editor.
    private static async Task<string> Row(ISession session, int id)
    {
        var rows = await session.BooksNamed(id).ToListAsync();
        var book = rows.Single();

        return FormattableString.Invariant(
            $"{book.Title}|{book.Subtitle}|{book.Pages}|{book.Extra}|{book.Price:0.##}|{book.Author.Id}|{book.Editor?.Id}"
        );
    }
}
