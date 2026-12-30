using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

// Feature 039: completion over collections with tables of their own (048).
public sealed class CompletionCollectionTableTests
{
    private const string Shop = """
        module shop

        record Address {
            street: String
        }

        entity Customer {
            id: Int @primary
            tags: Set<String>(table: "customer_tags")
            addresses: List<Address>(table: "customer_addresses")
            places: Map<String, Address>(table: "customer_places")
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
    [Arguments("rows: List<|>(\n}\n\n@table(\"rows\")\nentity Row { id: Int @primary }")]
    [Arguments("rows: List<|>(\n  other: Int\n  table: String\n}\nentity Row { id: Int @primary }")]
    [Arguments("rows: List<|>(\n  table: String\n}\nentity Row { id: Int @primary }")]
    [Arguments(
        "rows: List<|>(\n}\nentity Row { id: Int @primary; tags: Set<String>(table: \"t\") }"
    )]
    public async Task Options_are_not_sought_past_an_open_parenthesis(string rest)
    {
        var labels = Asked.Labels(Shop + "entity Holder {\n  id: Int @primary\n  " + rest);

        await Assert.That(labels).Contains("Customer");
        await Assert.That(labels).DoesNotContain("Address");
    }

    [Test]
    public async Task A_table_that_has_the_name_of_an_option_is_not_that_option()
    {
        var labels = Asked.Labels(
            Shop + "entity Other { id: Int @primary; notes: List<|>(table: \"value\"); }"
        );

        await Assert.That(labels).Contains("Address");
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
                + $"query q() {{ from c in Customer where any(from x in c.addresses where {written}) select c {{ id }} }}"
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
            Shop
                + "query q() { from c in Customer where any(from x in c.places where x.|) select c { id } }"
        );

        var shaped = Asked.Labels(
            Shop + "query q() { from c in Customer select c { addresses: { | } } }"
        );

        await Assert.That(keys).Contains("key");
        await Assert.That(shaped).Contains("position");
        await Assert.That(shaped).Contains("customer");
    }

    [Test]
    [Arguments("c.addresses.|", "Contains", "Any,All,Count,ContainsKey,Sum")]
    [Arguments("c.tags.|", "Contains", "Any,All,Count,ContainsKey,Sum,Max")]
    [Arguments("c.places.|", "ContainsKey", "Any,All,Count,Contains,Sum")]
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
            module shop

            record Address { street: String }

            entity Customer {
                id: Int @primary
                tags: Set<String>(table: "customer_tags")
                places: Map<String, Address>(table: "customer_places")
                orders: Map<String, Order>(key: code)
            }

            entity Order { id: Int @primary; code: String; customer: Customer }

            """
                + $"query q(word: String, number: Int) {{ from c in Customer where {written} select c {{ id }} }}"
        );

        await Assert.That(labels).Contains("word").And.DoesNotContain("number");
    }

    // An item of a record is a parameter of that record, and no value (048).
    [Test]
    [Arguments("c.homes += |", true)]
    [Arguments("c.homes = |", true)]
    [Arguments("c.places[word] = |", true)]
    [Arguments("c.places -= |", false)]
    [Arguments("c.name = |", false)]
    public async Task Only_a_parameter_of_the_record_is_offered_as_an_item(
        string written,
        bool isOfRecords
    )
    {
        var labels = Asked.Labels(
            """
            module shop

            record Address { street: String }
            record Other { street: String }

            entity Customer {
                id: Int @primary
                name: String
                homes: List<Address>(table: "customer_homes")
                places: Map<String, Address>(table: "customer_places")
            }

            function title(): String;

            """
                + "mutation m(word: String, home: Address, homes: List<Address>, other: Other) "
                + $"{{ update Customer c where c.id == 1 set {{ {written} }} }}"
        );

        if (isOfRecords)
        {
            await Assert.That(labels).Contains("home").And.Contains("homes");
            await Assert.That(labels).DoesNotContain("word").And.DoesNotContain("other");
            await Assert.That(labels).DoesNotContain("title").And.DoesNotContain("session");
        }
        else
        {
            await Assert.That(labels).Contains("word");
        }
    }

    [Test]
    [Arguments("query q(a: |) { from c in Customer select c }")]
    [Arguments("query q(a: List<|>) { from c in Customer select c }")]
    [Arguments("query q(a: Map<String, |>) { from c in Customer select c }")]
    public async Task A_record_types_a_parameter(string unit)
    {
        await Assert.That(Asked.Labels(Shop + unit)).Contains("Address");
    }

    // The name means the keyless entity of this module, which cannot type a bare parameter (086).
    [Test]
    [Arguments("entity Mark { label: String }", false)]
    [Arguments("", true)]
    public async Task A_record_of_another_module_is_offered_where_its_name_means_it(
        string declared,
        bool isOffered
    )
    {
        var labels = Asked.Labels(
            $"module shop; {declared} query q(a: |) {{ from c in Customer select c }}",
            "module freight; record Mark { at: Int }"
        );

        await Assert.That(labels.Contains("Mark")).IsEqualTo(isOffered);
    }

    // A member ends at the end of its line (090), so what follows the type may be another declaration.
    [Test]
    [Arguments("Set<|>")]
    [Arguments("List<|>")]
    [Arguments("Map<String, |>")]
    public async Task An_entity_is_offered_where_the_annotation_of_the_next_entity_names_a_table(
        string type
    )
    {
        var labels = Asked.Labels(BeforeAnAnnotatedEntity(type));

        await Assert.That(labels).Contains("Row");
    }

    [Test]
    [Arguments("List<|>", false, true)]
    [Arguments("List<|>(table: \"t\")", true, false)]
    public async Task What_a_collection_holds_follows_its_own_options(
        string type,
        bool offersRecord,
        bool offersEntity
    )
    {
        var labels = Asked.Labels(BeforeAnAnnotatedEntity(type));

        await Assert.That(labels.Contains("Address")).IsEqualTo(offersRecord);
        await Assert.That(labels.Contains("Row")).IsEqualTo(offersEntity);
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

    private static string BeforeAnAnnotatedEntity(string type) =>
        $$"""
            module shop

            record Address {
                street: String
            }

            entity Holder {
                id: Int @primary
                rows: {{type}}
            }

            @table("rows")
            entity Row {
                id: Int @primary
            }
            """;
}
