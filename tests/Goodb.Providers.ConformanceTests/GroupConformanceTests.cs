using System.Runtime.CompilerServices;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Shop;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Units of a group (022) are views of the session. Asserted on PostgreSQL and SQLite.</summary>
public sealed class GroupConformanceTests
{
    [Test]
    public async Task Units_of_a_group_split_over_two_files_read_and_write()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            var products = session.Products;

            await products.Create(1, "Syrup", 3);
            await products.Create(2, "Honey", 8);
            var renamed = await products.Rename(1, "Maple syrup");
            var restocked = await products.Restock(1, 5);
            await products.CreateReviewed(3, "Jam", 1, review: 30, stars: 4);
            await session.Reviews.Create(31, product: 3, stars: 2);

            var byId = await products.ById(1).ToListAsync();
            var all = await products.Search().ToListAsync();
            var filtered = await products.Search(minStock: 5, name: "Honey").ToListAsync();
            var reviewed = (await products.WithReviews(3).ToListAsync()).Single();
            var label = (await products.Label(2).ToListAsync()).Single();
            var summary = (await products.Summary(2).ToListAsync()).Single();
            var review = (await session.Reviews.ById(30).ToListAsync()).Single();
            var removed = await products.Remove(2);
            var inStock = await session.ProductsInStock(2).ToListAsync();

            return (IReadOnlyList<string>)
                [
                    $"renamed {renamed}",
                    $"restocked {restocked!.Name} {restocked.Stock}",
                    "by id " + Named(byId),
                    "all " + Named(all),
                    "filtered " + Named(filtered),
                    $"reviewed {reviewed.Name} "
                        + string.Join(",", reviewed.Reviews.Select(x => x.Stars).Order()),
                    $"label {label.Title} {label.Units}",
                    $"summary {summary.Title} {summary.Units}",
                    $"review {review.Stars}",
                    $"removed {removed}",
                    "in stock " + Named(inStock),
                ];
        });

        await Assert
            .That(postgres)
            .IsEquivalentTo([
                "renamed 1",
                "restocked Maple syrup 5",
                "by id Maple syrup",
                "all Maple syrup,Honey,Jam",
                "filtered Honey",
                "reviewed Jam 2,4",
                "label Honey 8",
                "summary Honey 8",
                "review 4",
                "removed 1",
                "in stock Maple syrup",
            ]);

        await Assert.That(sqlite).IsEquivalentTo(postgres);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_group_takes_part_in_the_transaction_of_its_session(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var products = session.Products;

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await products.Create(1, "from the session", 1);
            await transaction.Session.Products.Create(2, "from the transaction", 1);
            await session.Products.CreateReviewed(3, "with a binding", 1, review: 1, stars: 1);
            await Assert.That(await Count(session)).IsEqualTo(3);
        }

        await Assert.That(await Count(session)).IsEqualTo(0);

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await transaction.Session.Products.Create(4, "kept", 1);
            await transaction.CommitAsync();
        }

        await Assert.That(await Count(session)).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_member_written_by_hand_works_on_the_group(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.Products.AddAll(["first", "second"]);

        await Assert
            .That(Named(await session.Products.Search().ToListAsync()))
            .IsEqualTo("first,second");
    }

    [Test]
    public async Task Reaching_a_group_allocates_nothing()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert.That(Unsafe.SizeOf<ProductsGroup>()).IsEqualTo(IntPtr.Size);
        await Assert.That(AllocatedByReaching(session)).IsEqualTo(0);
    }

    private static long AllocatedByReaching(ISession session)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();

        for (var i = 0; i < 1000; i++)
        {
            _ = session.Products.Session;
        }

        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static string Named(IReadOnlyList<Product> products) =>
        string.Join(",", products.Select(x => x.Name));

    private static async Task<int> Count(ISession session) =>
        (await session.Products.Search().ToListAsync()).Count;
}
