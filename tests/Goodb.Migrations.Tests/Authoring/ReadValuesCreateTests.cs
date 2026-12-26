using System.Threading.Tasks;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>047: a collection of values that an entity holds is nothing in the database.</summary>
public sealed class ReadValuesCreateTests
{
    private const string Members = """
        emails: Set<String>(from: Contact, value: address);
        history: List<String>(from: Contact, value: address, order: [position]);
        titles: Map<String, String>(from: ProductTitle, key: locale, value: text);
        """;

    [Test]
    public async Task Create_writes_nothing_when_one_is_added_or_taken_away()
    {
        var rounds = new CreateRounds();
        var without = CreateRounds.Read([("schema/app.goql", Schema(""))]);
        var with = CreateRounds.Read([("schema/app.goql", Schema(Members))]);

        await Assert.That(without.HasErrors).IsFalse();
        await Assert.That(with.HasErrors).IsFalse();

        await Assert.That(rounds.Create(without)).IsNull();
        await Assert.That(rounds.Create(with)).IsNull();
        await Assert.That(rounds.Create(without)).IsNull();

        await Assert.That(rounds.Migrations.Count).IsEqualTo(1);
    }

    private static string Schema(string members) =>
        $$"""
            module app;
            entity Product { id: Long @primary; {{members}} }
            entity Contact { id: Long @primary; product: Product; address: String; position: Int; }
            @unique(product, locale)
            entity ProductTitle { id: Long @primary; product: Product; locale: String; text: String; }
            """;
}
