using Goodb.Providers.ConformanceTests.Schema.Catalog;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>The members of a composition reach the <c>into</c> record by name, whatever their order.</summary>
public sealed class IntoConformanceTests
{
    [Test]
    public async Task Members_fill_the_parameters_of_their_names()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            var article = Guid.NewGuid();

            await session.CreateAuthorWithArticle(Guid.NewGuid(), "ada", article, "notes");

            var dto = (await session.ArticleDtoReordered(article).ToListAsync()).Single();

            return [dto.Headline, dto.AuthorName];
        });

        await Assert.That(postgres.SequenceEqual(["notes", "ada"])).IsTrue();
        await Assert.That(sqlite.SequenceEqual(postgres)).IsTrue();
    }
}
