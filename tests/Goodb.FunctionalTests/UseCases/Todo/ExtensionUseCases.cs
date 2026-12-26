using Goodb.FunctionalTests.Domain.Todo;
using Goodb.FunctionalTests.Infra;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.FunctionalTests.UseCases.Todo;

/// <summary>043: the extensions that a schema declares are active in the database that the program creates.</summary>
public sealed class ExtensionUseCases
{
    [Test]
    public async Task A_declared_extension_is_active_in_a_created_database()
    {
        await using var session = await PostgresFixture.OpenSessionAsync();

        var words = new List<string>();

        await foreach (var word in session.WithoutAccents("é"))
        {
            words.Add(word);
        }

        await Assert.That(words).IsEquivalentTo(["e"]);
    }
}
