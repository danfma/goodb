using Goodb.Providers.ConformanceTests.Schema.Catalog;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>The values that <c>with</c> bindings hold reach members of their types.</summary>
public sealed class WithBindingConformanceTests
{
    [Test]
    public async Task Bound_key_and_bound_member_are_stored_as_they_are()
    {
        var writer = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            var id = Guid.NewGuid();

            var returned = await session.CreateArticleNamedAfterItsWriter(writer, "ada", id);
            var article = await session.GetAsync(new ArticleKey(id));

            return [returned, article!.Title, article.Writer.Id.ToString()];
        });

        await Assert.That(postgres.SequenceEqual(["ada", "ada", writer.ToString()])).IsTrue();
        await Assert.That(sqlite.SequenceEqual(postgres)).IsTrue();
    }
}
