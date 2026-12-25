using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Quoting;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A <c>List</c> comes back in its order and a <c>Map</c> under its key (030), on both databases.</summary>
public sealed class CollectionOrderConformanceTests
{
    private const int LineCount = 120;

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Every_member_of_an_element_follows_the_order(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var lines = await CreateQuoteWithLines(session, 1);

        var quote = await Single(session.QuoteLines(1));

        var read = quote.Lines.Select(x => new Line(
            x.Id,
            x.Position,
            x.Rank,
            x.Weight,
            x.Title,
            x.Remark
        ));

        await Assert
            .That(read.SequenceEqual(lines.OrderBy(x => x.Position).ThenBy(x => x.Id)))
            .IsTrue();

        await Assert.That(quote.Customer).IsEqualTo("customer 1");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Each_list_has_its_own_order_without_showing_what_orders_it(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var lines = await CreateQuoteWithLines(session, 1);

        foreach (var number in Shuffled(Enumerable.Range(1, 30)))
        {
            await session.CreateStep(1, number, $"label {number % 4}");
        }

        var quote = await Single(session.QuoteOrders(1));

        await AssertIds(
            quote.Lines.Select(x => x.Id),
            lines.OrderBy(x => x.Position).ThenBy(x => x.Id)
        );

        await AssertIds(
            quote.ByRank.Select(x => x.Id),
            lines.OrderByDescending(x => x.Rank).ThenBy(x => x.Position).ThenBy(x => x.Id)
        );

        await AssertIds(
            quote.ByWeight.Select(x => x.Id),
            lines.OrderBy(x => x.Weight).ThenBy(x => x.Id)
        );

        await AssertIds(
            quote.ByRemark.Select(x => x.Id),
            lines.OrderByDescending(x => x.Remark, StringComparer.Ordinal).ThenBy(x => x.Id)
        );

        var byTitle = lines
            .OrderByDescending(x => x.Title, StringComparer.Ordinal)
            .ThenByDescending(x => x.Id)
            .Select(x => x.Rank);

        await Assert.That(quote.ByTitle.Select(x => x.Rank).SequenceEqual(byTitle)).IsTrue();

        var steps = Enumerable.Range(1, 30).OrderBy(x => x % 4).ThenBy(x => x);

        await Assert.That(quote.Steps.Select(x => x.Number).SequenceEqual(steps)).IsTrue();
        await Assert.That(quote.Customer).IsEqualTo("customer 1");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Page_of_parents_keeps_every_element_in_order(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var lines = new Dictionary<long, List<Line>>();

        foreach (var id in new long[] { 3, 1, 4, 2 })
        {
            lines[id] = await CreateQuoteWithLines(session, id);
            await session.CreateNote(id, id, $"note {id}");
            await CreateDiscount(session, id, id, "a", (int)id);
        }

        var page = await session.QuotePage(1, 2).ToListAsync();

        await Assert.That(page.Select(x => x.Id).SequenceEqual([3L, 2L])).IsTrue();

        foreach (var quote in page)
        {
            await AssertIds(
                quote.Lines.Select(x => x.Id),
                lines[quote.Id].OrderBy(x => x.Position).ThenBy(x => x.Id)
            );

            await Assert.That(quote.Discounts["a"].Amount).IsEqualTo(quote.Id + 0.5m);
            await Assert.That(quote.Notes.Single().Text).IsEqualTo($"note {quote.Id}");
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Collections_below_a_reference_are_ordered_and_keyed(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var lines = await CreateQuoteWithLines(session, 1);
        await CreateDiscount(session, 1, 1, "spring", 1);

        var line = await Single(session.LineSiblings(lines[5].Id));

        await AssertIds(
            line.Quote.Lines.Select(x => x.Id),
            lines.OrderBy(x => x.Position).ThenBy(x => x.Id)
        );

        await Assert.That(line.Quote.Discounts["spring"].Amount).IsEqualTo(1.5m);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Ordered_elements_keep_their_references(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.CreateQuote(1, "ada");
        await session.CreateProduct(1, "anvil");
        await session.CreateProduct(2, "rope");

        foreach (var id in new long[] { 4, 2, 5, 1, 3 })
        {
            var product = id == 3 ? (long?)null : 1 + id % 2;
            await session.CreateLine(id, 1, (int)(10 - id), 0, 1, "line");

            if (product is { } chosen)
            {
                await session.SetProduct(id, chosen);
            }
        }

        var quote = await Single(session.QuoteProducts(1));

        var read = quote.Lines.Select(x => $"{x.Id}:{x.Product?.Name}");

        await Assert.That(string.Join(' ', read)).IsEqualTo("5:rope 4:anvil 3: 2:anvil 1:rope");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Map_looks_up_each_element_by_its_key(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.CreateQuote(1, "ada");
        await session.CreateQuote(2, "bob");

        foreach (var number in Shuffled(Enumerable.Range(1, 50)))
        {
            await CreateDiscount(session, number, 1, $"code {number}", number);
        }

        await CreateDiscount(session, 100, 2, "code 1", 1);
        await session.CreateSwitch(1, 1, false, "off");
        await session.CreateSwitch(2, 1, true, "on");
        await session.CreateNote(1, 1, "note");

        var quote = await Single(session.QuoteDiscounts(1));

        await Assert.That(quote.Discounts.Count).IsEqualTo(50);

        for (var number = 1; number <= 50; number++)
        {
            var amount = number + 0.5m;

            await Assert.That(quote.Discounts[$"code {number}"].Amount).IsEqualTo(amount);
            await Assert.That(quote.ById[number].Code).IsEqualTo($"code {number}");
            await Assert.That(quote.ByTier[number].Amount).IsEqualTo(amount);
            await Assert.That(quote.ByDay[Day(number)].Amount).IsEqualTo(amount);
            await Assert.That(quote.ByStamp[Stamp(number)].Amount).IsEqualTo(amount);
            await Assert.That(quote.ByToken[Token(number)].Amount).IsEqualTo(amount);
            await Assert.That(quote.ByRate[number * 1.10m].Amount).IsEqualTo(amount);
            await Assert.That(quote.ByLetter[Letter(number)].Amount).IsEqualTo(amount);
        }

        await Assert.That(quote.Switches[true].Label).IsEqualTo("on");
        await Assert.That(quote.Switches[false].Label).IsEqualTo("off");
        await Assert.That(quote.Notes.Single().Text).IsEqualTo("note");
        await Assert.That(quote.Tags.Single().Text).IsEqualTo("note");
        await Assert.That(quote.Customer).IsEqualTo("ada");

        var keyed = await Single(session.QuoteDiscountsWithKeys(1));

        await Assert.That(keyed.Discounts["code 7"].Code).IsEqualTo("code 7");
        await Assert.That(keyed.ByTier[7].Tier).IsEqualTo(7);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Parent_without_elements_has_empty_collections(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.CreateQuote(1, "ada");

        var orders = await Single(session.QuoteOrders(1));
        var discounts = await Single(session.QuoteDiscounts(1));
        var whole = await Single(session.QuoteWhole(1));

        await Assert.That(orders.Lines).IsEmpty();
        await Assert.That(orders.Steps).IsEmpty();
        await Assert.That(discounts.Discounts.Count).IsEqualTo(0);
        await Assert.That(discounts.Switches.Count).IsEqualTo(0);
        await Assert.That(whole.Customer).IsEqualTo("ada");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Entity_that_contains_itself_orders_its_children(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.CreateRootTopic(1, "book");
        await session.CreateTopic(2, 1, 3, "three");
        await session.CreateTopic(3, 1, 1, "one");
        await session.CreateTopic(4, 1, 2, "two");

        var book = await Single(session.TopicChildren(1));

        await Assert
            .That(string.Join(' ', book.Children.Select(x => x.Title)))
            .IsEqualTo("one two three");
    }

    // A database that was not created from the schema may lack the unique constraint of a map.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Two_elements_of_one_key_fail_the_read_and_lose_none(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.CreateQuote(1, "ada");
        await DropUniqueCode(harness, provider);
        await CreateDiscount(session, 1, 1, "a", 1);
        await CreateDiscount(session, 2, 1, "a", 2);

        await Assert
            .That(async () => await Single(session.QuoteDiscounts(1)))
            .Throws<ArgumentException>();
    }

    // SQLite cannot drop a constraint of a table, so the table is made again without it.
    private static async Task DropUniqueCode(ProviderHarness harness, string provider)
    {
        if (provider == "postgres")
        {
            await harness.ExecuteAsync(
                "ALTER TABLE quoting.discount DROP CONSTRAINT discount_quote_id_code_key"
            );

            return;
        }

        await harness.ExecuteAsync(
            """
            DROP TABLE "quoting.discount";
            CREATE TABLE "quoting.discount" (id INTEGER PRIMARY KEY, quote_id INTEGER, code TEXT, tier INTEGER,
              day TEXT, stamp TEXT, token TEXT, rate TEXT, letter TEXT, amount TEXT);
            """
        );
    }

    private static async Task<List<Line>> CreateQuoteWithLines(ISession session, long quote)
    {
        await session.CreateQuote(quote, $"customer {quote}");
        var lines = new List<Line>();

        foreach (var number in Shuffled(Enumerable.Range(1, LineCount)))
        {
            // Many lines share each value, and the weights sort as numbers, not as texts.
            var line = new Line(
                quote * 1000 + number,
                number % 17,
                number % 5,
                (number % 13 - 4) * 2.75m,
                $"title {(char)('a' + number % 7)}",
                number % 6 == 0 ? null : $"remark {(char)('a' + number % 11)}"
            );

            await session.CreateLine(
                line.Id,
                quote,
                line.Position,
                line.Rank,
                line.Weight,
                line.Title
            );

            if (line.Remark is not null)
            {
                await session.SetRemark(line.Id, line.Remark);
            }

            lines.Add(line);
        }

        return lines;
    }

    private static async Task CreateDiscount(
        ISession session,
        long id,
        long quote,
        string code,
        int number
    ) =>
        await session.CreateDiscount(
            id,
            quote,
            code,
            number,
            Day(number),
            Stamp(number),
            Token(number),
            number * 1.10m,
            Letter(number),
            number + 0.5m
        );

    private static DateOnly Day(int number) => new DateOnly(2026, 1, 1).AddDays(number);

    private static DateTime Stamp(int number) =>
        new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks(number * 10L);

    private static Guid Token(int number) => new(number, 0, 0, new byte[8]);

    private static char Letter(int number) => (char)('A' + number);

    // The same order on every run, and not the order of the numbers.
    private static int[] Shuffled(IEnumerable<int> numbers)
    {
        var shuffled = numbers.ToArray();
        new Random(30).Shuffle(shuffled);

        return shuffled;
    }

    private static async Task AssertIds(IEnumerable<long> read, IEnumerable<Line> expected) =>
        await Assert.That(read.SequenceEqual(expected.Select(x => x.Id))).IsTrue();

    private static async Task<T> Single<T>(IAsyncEnumerable<T> rows) =>
        (await rows.ToListAsync()).Single();

    private sealed record Line(
        long Id,
        int Position,
        int Rank,
        decimal Weight,
        string Title,
        string? Remark
    );
}
