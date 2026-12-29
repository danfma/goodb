using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Catalog;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>What each JSON type promises on every database (020).</summary>
public sealed class JsonConformanceTests
{
    // Spacing, key order, a repeated key, a long number and an escape that jsonb refuses.
    private const string Raw =
        """{ "b":1,  "a": 12345678901234567890.10, "b": 2, "zero": "\u0000" }""";

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task JsonText_gives_back_the_exact_text(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var (batch, memo) = (Guid.NewGuid(), Guid.NewGuid());
        await session.CreateBatch(batch, "memos");
        await session.CreateMemo(memo, batch, "{}", Raw);

        var entity = await session.GetAsync(new MemoKey(memo));
        var element = (await Drain(session.BatchMemos(batch))).Single().Memos.Single();

        await Assert.That(entity!.Raw).IsEqualTo(Raw);
        await Assert.That(entity.MaybeRaw).IsNull();
        await Assert.That(element.Raw).IsEqualTo(Raw);
        await Assert.That(element.MaybeRaw).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Json_filters_by_equality(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var (batch, first, second) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await session.CreateBatch(batch, "memos");
        await session.CreateMemo(first, batch, """{"n": 1}""", "1");
        await session.CreateMemo(second, batch, """{"n": 2}""", "2");

        var equal = await Drain(session.MemosWith("""{"n": 1}"""));
        var different = await Drain(session.MemosWithout("""{"n": 1}"""));
        var searched = await Drain(session.SearchMemos("""{"n": 2}"""));
        var everything = await Drain(session.SearchMemos());
        var rewritten = await session.RewriteMemos("""{"n": 1}""", Raw);

        await Assert.That(equal.Single().Id).IsEqualTo(first);
        await Assert.That(different.Single().Id).IsEqualTo(second);
        await Assert.That(searched.Single().Id).IsEqualTo(second);
        await Assert.That(everything.Count).IsEqualTo(2);
        await Assert.That(rewritten).IsEqualTo(1);
        await Assert.That((await session.GetAsync(new MemoKey(first)))!.MaybeRaw).IsEqualTo(Raw);
    }

    [Test]
    public async Task Json_equality_ignores_the_order_of_keys_on_PostgreSQL()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        var batch = Guid.NewGuid();
        await session.CreateBatch(batch, "memos");
        await session.CreateMemo(Guid.NewGuid(), batch, """{"a": 1, "b": 2}""", "0");

        await Assert.That((await Drain(session.MemosWith("""{"b":2,"a":1}"""))).Count).IsEqualTo(1);
    }

    private static async Task<List<T>> Drain<T>(IAsyncEnumerable<T> rows)
    {
        var all = new List<T>();

        await foreach (var row in rows)
        {
            all.Add(row);
        }

        return all;
    }
}
