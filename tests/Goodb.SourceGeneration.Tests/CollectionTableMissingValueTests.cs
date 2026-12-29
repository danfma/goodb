using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A value that may be missing (052) beside a collection with a table (048): no item, key or owner of one is missing,
/// and only an optional member of a <c>record</c> is.
/// </summary>
public sealed class CollectionTableMissingValueTests
{
    private const string Schema = """
        module app;
        record Address {
          street: String;
          zip: String?;
        }
        entity Product {
          id: Long @primary;
          name: String;
          tags: Set<String>(table: "product_tags");
          steps: List<String>(table: "product_steps");
          titles: Map<String, String>(table: "product_titles");
          addresses: List<Address>(table: "product_addresses");
          places: Map<String, Address>(table: "product_places");
        }
        """;

    private const string Parameters =
        "id: Long, maybe_id: Long?, text: String, maybe: String?, address: Address, "
        + "maybe_address: Address?";

    [Test]
    [Arguments("p.tags += maybe")]
    [Arguments("p.tags -= maybe")]
    [Arguments("p.steps += maybe")]
    [Arguments("p.tags += null")]
    [Arguments("p.tags -= null")]
    [Arguments("p.tags = null")]
    [Arguments("p.titles[maybe] = text")]
    [Arguments("p.titles[text] = maybe")]
    [Arguments("p.titles[null] = text")]
    [Arguments("p.titles[text] = null")]
    [Arguments("p.titles -= maybe")]
    [Arguments("p.titles -= null")]
    [Arguments("p.addresses += maybe_address")]
    [Arguments("p.addresses -= maybe_address")]
    [Arguments("p.places[text] = maybe_address")]
    [Arguments("p.places[maybe] = address")]
    public async Task No_item_and_no_key_of_one_is_missing(string assignment)
    {
        var diagnostics = Filled.Diagnostics(
            Schema,
            $"mutation m({Parameters}) {{ update Product p where p.id == id set {{ {assignment} }} }}"
        );

        await Assert.That(string.Join('\n', diagnostics)).Contains("ORM");
        await Assert.That(string.Join('\n', diagnostics)).DoesNotContain("CS");
    }

    [Test]
    [Arguments("where p.tags.Contains(maybe)")]
    [Arguments("where maybe in p.steps")]
    [Arguments("where p.titles.ContainsKey(maybe)")]
    [Arguments("where p.tags.Contains(null)")]
    [Arguments("where p.addresses.Contains(maybe_address)")]
    [Arguments("where any(from x in p.tags where x == maybe)")]
    [Arguments("where any(from a in p.addresses where a.zip == null)")]
    public async Task No_item_that_may_be_missing_is_sought(string filter)
    {
        var diagnostics = Filled.Diagnostics(
            Schema,
            $"query q({Parameters}) {{ from p in Product {filter} select p {{ id }} }}"
        );

        await Assert.That(string.Join('\n', diagnostics)).Contains("ORM");
        await Assert.That(string.Join('\n', diagnostics)).DoesNotContain("CS");
    }

    [Test]
    [Arguments("a: Map<String, Address>?")]
    [Arguments("a: List<Address>?")]
    [Arguments("a: Set<String>?")]
    public async Task No_collection_of_items_is_missing(string parameter)
    {
        var diagnostics = Filled.Diagnostics(
            Schema,
            $"mutation m(id: Long, {parameter}) {{ update Product p where p.id == id set {{ p.name = \"x\" }} }}"
        );

        await Assert.That(string.Join('\n', diagnostics)).Contains("ORM");
    }

    [Test]
    [Arguments("insert Product p { p.id = maybe_id p.name = text p.tags += text }")]
    [Arguments("insert Product p { p.id = maybe_id p.name = text }")]
    [Arguments("update Product p where p.id == maybe_id set { p.tags += text }")]
    public async Task The_owner_is_not_missing(string statement)
    {
        var diagnostics = Filled.Diagnostics(Schema, $"mutation m({Parameters}) {{ {statement} }}");

        await Assert.That(string.Join('\n', diagnostics)).Contains("ORM");
        await Assert.That(string.Join('\n', diagnostics)).DoesNotContain("CS");
    }

    [Test]
    [Arguments("where any(from a in p.addresses where a.zip is null)")]
    [Arguments("where any(from a in p.addresses where a.zip != text)")]
    [Arguments("where any(from a in p.places where a.zip is not null)")]
    public async Task An_optional_member_of_an_item_is_asked_for_its_absence(string filter)
    {
        var units = $"query q({Parameters}) {{ from p in Product {filter} select p {{ id }} }}";

        await Assert.That(Filled.Diagnostics(Schema, units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, units)).IsEmpty();
    }
}
