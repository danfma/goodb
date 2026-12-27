using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Rack;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A collection with a table of its own (048) is read from the rows of that table, on both databases.</summary>
public sealed class CollectionTableReadConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_values_of_each_collection_are_read_with_their_owner(string provider)
    {
        await using var harness = await WithProducts(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var product = (await session.ProductValues(1).ToListAsync()).Single();

        await Assert.That(product.Titles["en"]).IsEqualTo("Chair");
        await Assert.That(product.Titles["pt"]).IsEqualTo("Cadeira");
        await Assert.That(product.Tags.SetEquals(["wood", "brown"])).IsTrue();
        await Assert.That(string.Join(",", product.Steps)).IsEqualTo("cut,glue,cut");
        await Assert.That(product.Prices[10]).IsEqualTo(9.50m);
        await Assert.That(product.Seen.Count).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_owner_without_rows_has_empty_collections(string provider)
    {
        await using var harness = await WithProducts(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var product = (await session.ProductValues(2).ToListAsync()).Single();

        await Assert.That(product.Titles.Count).IsEqualTo(0);
        await Assert.That(product.Tags.Count).IsEqualTo(0);
        await Assert.That(product.Steps.Count).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_rows_of_a_collection_are_asked_about(string provider)
    {
        await using var harness = await WithProducts(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var tagged = (await session.ProductsTagged("wood").ToListAsync()).Single();
        var titled = await session.ProductsTitled("pt").ToListAsync();
        var untitled = await session.ProductsTitled("fr").ToListAsync();
        var priced = await session.ProductsPricedAbove(9m).ToListAsync();
        var dearer = await session.ProductsPricedAbove(100m).ToListAsync();
        var stepped = await session.ProductsStepped("glue").ToListAsync();

        await Assert.That(tagged.Id).IsEqualTo(1);
        await Assert.That(tagged.Tags).IsEqualTo(2);
        await Assert.That(tagged.Steps).IsEqualTo(0);
        await Assert.That(titled.Single().Id).IsEqualTo(1);
        await Assert.That(untitled.Count).IsEqualTo(0);
        await Assert.That(priced.Single().Id).IsEqualTo(1);
        await Assert.That(dearer.Count).IsEqualTo(0);
        await Assert.That(stepped.Single().Id).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Deleting_the_owner_deletes_its_rows(string provider)
    {
        await using var harness = await WithProducts(provider);

        await harness.ExecuteAsync($"DELETE FROM {Table(provider, "product")} WHERE id = 1");

        var left = await harness.RowsAsync(
            $"SELECT count(*) FROM {Table(provider, "product_tags")}"
        );

        await Assert.That(left.Single()).IsEqualTo("0");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_items_of_a_struct_are_read_as_records(string provider)
    {
        await using var harness = await WithAddresses(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var customer = (await session.CustomerAddresses(1).ToListAsync()).Single();
        var streets = (await session.CustomerStreets(1).ToListAsync()).Single();
        var found = await session.CustomersOn("Oak").ToListAsync();
        var missing = await session.CustomersOn("Elm").ToListAsync();

        await Assert.That(customer.Addresses.Count).IsEqualTo(2);
        await Assert.That(customer.Addresses[0]).IsEqualTo(new Address("Pine", 1, null));
        await Assert.That(customer.Addresses[1]).IsEqualTo(new Address("Oak", 2, "900"));
        await Assert.That(customer.Places["home"]).IsEqualTo(new Address("Ash", 3, "100"));
        await Assert
            .That(string.Join(",", streets.Addresses.Select(x => x.Street)))
            .IsEqualTo("Pine,Oak");
        await Assert.That(found.Single().Count).IsEqualTo(2);
        await Assert.That(found.Single().Numbered).IsTrue();
        await Assert.That(missing.Count).IsEqualTo(0);
    }

    // FR-032: the columns that the table has for itself are read where a member of an item is.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_position_the_key_and_the_owner_of_an_item_filter_its_owners(
        string provider
    )
    {
        await using var harness = await WithAddresses(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var first = await session.CustomersFirstStreet("Pine").ToListAsync();
        var notFirst = await session.CustomersFirstStreet("Oak").ToListAsync();
        var later = await session.CustomersWithALaterStreet("Oak").ToListAsync();
        var notLater = await session.CustomersWithALaterStreet("Pine").ToListAsync();
        var own = await session.CustomersAddressedBySelf().ToListAsync();
        var home = await session.CustomersWithAPlace("home").ToListAsync();
        var work = await session.CustomersWithAPlace("work").ToListAsync();

        await Assert.That(first.Single().Id).IsEqualTo(1);
        await Assert.That(notFirst.Count).IsEqualTo(0);
        await Assert.That(later.Single().Count).IsEqualTo(2);
        await Assert.That(notLater.Count).IsEqualTo(0);
        await Assert.That(own.Single().Id).IsEqualTo(1);
        await Assert.That(home.Single().Id).IsEqualTo(1);
        await Assert.That(work.Count).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_position_and_the_owner_of_an_item_are_read_in_a_shape(string provider)
    {
        await using var harness = await WithAddresses(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var customer = (await session.CustomerPositions(1).ToListAsync()).Single();

        await Assert
            .That(string.Join(",", customer.Addresses.Select(x => $"{x.Position}:{x.Street}")))
            .IsEqualTo("0:Pine,1:Oak");
        await Assert.That(customer.Addresses.All(x => x.Customer.Id == 1)).IsTrue();
    }

    // A '-=' leaves a gap, so the position orders the items and is not their index from 0.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_position_is_not_the_index_of_an_item(string provider)
    {
        await using var harness = await WithAddresses(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.RemoveAddress(1, new Address("Pine", 1, null));

        var customer = (await session.CustomerPositions(1).ToListAsync()).Single();

        await Assert.That(customer.Addresses.Single().Position).IsEqualTo(1);
        await Assert
            .That((await session.CustomersFirstStreet("Oak").ToListAsync()).Count)
            .IsEqualTo(0);
    }

    private static async Task<ProviderHarness> WithAddresses(string provider)
    {
        var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddCustomer(1);

        await harness.ExecuteAsync(
            $"""
            INSERT INTO {Table(
                provider,
                "customer_addresses"
            )} (customer_id, seq, street, number, zip_code)
            VALUES (1, 1, 'Oak', 2, '900'), (1, 0, 'Pine', 1, NULL)
            """
        );

        await harness.ExecuteAsync(
            $"INSERT INTO {Table(provider, "customer_places")} (customer_id, label, street, number, zip_code) VALUES (1, 'home', 'Ash', 3, '100')"
        );

        return harness;
    }

    private static string Table(string provider, string name) =>
        provider == "postgres" || name == "product" ? Qualified(provider, name) : $"\"{name}\"";

    private static string Qualified(string provider, string name) =>
        provider == "postgres" ? $"\"rack\".\"{name}\"" : $"\"rack.{name}\"";

    // The rows are written by hand, as another tool would, so that reads are proved on their own.
    private static async Task<ProviderHarness> WithProducts(string provider)
    {
        var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddProduct(1, "chair");
        await session.AddProduct(2, "table");

        await harness.ExecuteAsync(
            $"""
            INSERT INTO {Table(provider, "product_titles")} (prod_ref, locale, text)
            VALUES (1, 'pt', 'Cadeira'), (1, 'en', 'Chair')
            """
        );

        await harness.ExecuteAsync(
            $"INSERT INTO {Table(provider, "product_tags")} (product_id, value) VALUES (1, 'wood'), (1, 'brown')"
        );

        await harness.ExecuteAsync(
            $"INSERT INTO {Table(provider, "product_steps")} (product_id, seq, value) VALUES (1, 2, 'cut'), (1, 0, 'cut'), (1, 1, 'glue')"
        );

        await harness.ExecuteAsync(
            $"INSERT INTO {Table(provider, "product_prices")} (product_id, key, value) VALUES (1, 10, {(provider == "postgres" ? "9.50" : "'9.50'")})"
        );

        return harness;
    }
}
