using Goodb.Providers.ConformanceTests.Schema.Shop;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A member written by hand on a group, over its generated units.</summary>
internal static class ProductGroupMembers
{
    extension(ProductsGroup products)
    {
        public async ValueTask AddAll(
            IReadOnlyList<string> names,
            CancellationToken cancellationToken = default
        )
        {
            await using var transaction = await products.Session.JoinOrBeginTransactionAsync(
                cancellationToken
            );

            for (var i = 0; i < names.Count; i++)
            {
                await products.Create(i + 1, names[i], stock: 0, cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
    }
}
