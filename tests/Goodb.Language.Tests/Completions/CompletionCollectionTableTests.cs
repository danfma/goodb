using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

// Feature 039: completion over collections with tables of their own (048).
public sealed class CompletionCollectionTableTests
{
    private const string Shop = """
        module shop;

        struct Address {
            street: String;
        }

        entity Customer {
            id: Int @primary;
            tags: Set<String>(table: "customer_tags");
            addresses: List<Address>(table: "customer_addresses");
            places: Map<String, Address>(table: "customer_places");
        }

        """;

    [Test]
    [Arguments("notes: Set<String>(|);", "table")]
    [Arguments("notes: List<Address>(|);", "table")]
    [Arguments("notes: Set<String>(table: \"t\", |);", "schema,owner,value")]
    [Arguments("notes: List<String>(table: \"t\", |);", "schema,owner,index,value")]
    [Arguments("notes: Map<String, String>(table: \"t\", key: \"k\", |);", "schema,owner,value")]
    public async Task The_options_of_a_table_are_offered(string member, string expected)
    {
        var labels = Asked.Labels(Shop + "entity Other { id: Int @primary; " + member + " }");

        foreach (var option in expected.Split(','))
        {
            await Assert.That(labels).Contains(option);
        }
    }

    [Test]
    [Arguments("x.|", "position,customer,street")]
    public async Task The_columns_of_the_table_are_members_of_an_item(
        string written,
        string expected
    )
    {
        var labels = Asked.Labels(
            Shop
                + $"query q() {{ from c in Customer where c.addresses.Any(x => {written}) select c {{ id }} }}"
        );

        foreach (var member in expected.Split(','))
        {
            await Assert.That(labels).Contains(member);
        }
    }

    [Test]
    public async Task The_key_of_a_map_and_the_shape_of_the_items_are_offered()
    {
        var keys = Asked.Labels(
            Shop + "query q() { from c in Customer where c.places.Any(x => x.|) select c { id } }"
        );
        var shaped = Asked.Labels(
            Shop + "query q() { from c in Customer select c { addresses: { | } } }"
        );

        await Assert.That(keys).Contains("key");
        await Assert.That(shaped).Contains("position");
        await Assert.That(shaped).Contains("customer");
    }

    [Test]
    [Arguments("c.addresses.|", "Any,All,Count,Contains", "ContainsKey,Sum")]
    [Arguments("c.tags.|", "Any,All,Count,Contains", "ContainsKey,Sum,Max")]
    [Arguments("c.places.|", "Any,All,Count,ContainsKey", "Contains,Sum")]
    public async Task A_table_is_asked_with_its_own_methods(
        string written,
        string offered,
        string refused
    )
    {
        var labels = Asked.Labels(
            Shop + $"query q() {{ from c in Customer where {written} select c {{ id }} }}"
        );

        foreach (var method in offered.Split(','))
        {
            await Assert.That(labels).Contains(method);
        }

        foreach (var method in refused.Split(','))
        {
            await Assert.That(labels).DoesNotContain(method);
        }
    }

    // What is looked for in a collection, and the key that names an item of a map, are of a type that it holds.
    [Test]
    [Arguments("c.tags.Contains(|)")]
    [Arguments("c.places.ContainsKey(|)")]
    [Arguments("c.orders[|]?.id == 1")]
    public async Task Only_what_a_collection_can_hold_is_offered(string written)
    {
        var labels = Asked.Labels(
            """
            module shop;

            struct Address { street: String; }

            entity Customer {
                id: Int @primary;
                tags: Set<String>(table: "customer_tags");
                places: Map<String, Address>(table: "customer_places");
                orders: Map<String, Order>(key: code);
            }

            entity Order { id: Int @primary; code: String; customer: Customer; }

            """
                + $"query q(word: String, number: Int) {{ from c in Customer where {written} select c {{ id }} }}"
        );

        await Assert.That(labels).Contains("word").And.DoesNotContain("number");
    }

    [Test]
    [Arguments("query q(a: |) { from c in Customer select c }")]
    [Arguments("query q(a: List<|>) { from c in Customer select c }")]
    [Arguments("query q(a: Map<String, |>) { from c in Customer select c }")]
    public async Task A_struct_types_a_parameter(string unit)
    {
        await Assert.That(Asked.Labels(Shop + unit)).Contains("Address");
    }

    // The name means the entity of this module, whose key is of one member and so types no parameter (040).
    [Test]
    [Arguments("entity Mark { id: Int @primary; }", false)]
    [Arguments("", true)]
    public async Task A_struct_of_another_module_is_offered_where_its_name_means_it(
        string declared,
        bool isOffered
    )
    {
        var labels = Asked.Labels(
            $"module shop; {declared} query q(a: |) {{ from c in Customer select c }}",
            "module freight; struct Mark { at: Int; }"
        );

        await Assert.That(labels.Contains("Mark")).IsEqualTo(isOffered);
    }

    [Test]
    public async Task A_collection_of_a_table_is_assigned_and_takes_no_null()
    {
        var assigned = Asked.Labels(
            Shop + "mutation m() { update Customer c where c.id == 1 set { | } }"
        );
        var value = Asked.Labels(
            Shop + "mutation m() { update Customer c where c.id == 1 set { c.tags = | } }"
        );

        await Assert.That(assigned).Contains("c.tags");
        await Assert.That(value).DoesNotContain("null");
    }
}
