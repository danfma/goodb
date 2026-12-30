using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

// Feature 039: completion over records and the insert from a list (055).
public sealed class CompletionRecordTests
{
    private const string Shop = """
        module shop

        entity Venue {
            id: Int @primary
            tenant: Int
        }

        entity Shift {
            id: Int @primary
            name: String
            note: String?
        }

        record NewShift {
            id: Int
            name: String
            note: String?
        }

        """;

    private const string Inserting = "mutation add(shifts: List<NewShift>, one: NewShift) { ";

    [Test]
    public async Task The_record_is_a_declaration_that_may_be_written()
    {
        await Assert.That(Asked.Labels(Shop + "rec|")).Contains("record");
    }

    [Test]
    [Arguments("mutation add(all: List<|")]
    [Arguments("mutation add(one: |")]
    public async Task A_record_is_offered_as_the_type_of_a_parameter(string unit)
    {
        await Assert.That(Asked.Labels(Shop + unit)).Contains("NewShift");
    }

    // A Bag of a record has no table, and no collection of one may be left out (048).
    [Test]
    [Arguments("mutation add(all: Set<|", true)]
    [Arguments("mutation add(all: Map<Int, |", true)]
    [Arguments("mutation add(all: List<|", true)]
    [Arguments("mutation add(all: Set<shop.|", true)]
    [Arguments("mutation add(all: Bag<|", false)]
    [Arguments("mutation add(all: Bag<shop.|", false)]
    [Arguments("mutation add(all: optional Set<|", false)]
    [Arguments("mutation add(all: optional Map<Int, |", false)]
    public async Task A_record_is_offered_as_the_element_of_a_collection_that_may_hold_one(
        string unit,
        bool isOffered
    )
    {
        var labels = Asked.Labels(Shop + unit);

        await Assert.That(labels.Contains("NewShift")).IsEqualTo(isOffered);
    }

    [Test]
    public async Task From_is_offered_after_the_alias_of_an_insert_of_a_unit_with_a_list()
    {
        await Assert.That(Mutation("insert Shift s |")).Contains("from");

        var withoutList = Asked.Labels(Shop + "mutation add(id: Int) { insert Shift s | }");

        await Assert.That(withoutList).DoesNotContain("from");
    }

    [Test]
    public async Task In_is_offered_after_the_item()
    {
        await Assert.That(Mutation("insert Shift s from row |")).IsEquivalentTo(["in"]);
    }

    [Test]
    public async Task The_lists_of_records_alone_are_offered_after_in()
    {
        await Assert.That(Mutation("insert Shift s from row in |")).IsEquivalentTo(["shifts"]);
    }

    [Test]
    public async Task The_body_is_offered_after_the_list()
    {
        await Assert.That(Mutation("insert Shift s from row in shifts |")).Contains("{ … }");
    }

    [Test]
    public async Task The_item_is_a_value_of_the_body_and_of_the_update_of_a_conflict()
    {
        var inBody = Mutation("insert Shift s from row in shifts { s.id = |");

        var inConflict = Mutation(
            "insert Shift s from row in shifts matched by s.id { s.id = row.id; s.name = row.name } "
                + "else update { s.name = |"
        );

        await Assert.That(inBody).Contains("row");
        await Assert.That(inConflict).Contains("row");
    }

    [Test]
    public async Task The_item_is_no_value_after_returning()
    {
        var returned = Mutation(
            "insert Shift s from row in shifts { s.id = row.id; s.name = row.name } returning { x = |"
        );

        await Assert.That(returned).DoesNotContain("row");
    }

    [Test]
    public async Task Order_by_and_item_alias_are_offered_after_returning_of_a_list_insert()
    {
        var afterReturning = Mutation(
            "insert Shift s from row in shifts { s.id = row.id; s.name = row.name } returning s |"
        );

        var afterOrder = Mutation(
            "insert Shift s from row in shifts { s.id = row.id; s.name = row.name } returning s order |"
        );

        var afterOrderBy = Mutation(
            "insert Shift s from row in shifts { s.id = row.id; s.name = row.name } returning s order by |"
        );

        var plainInsert = Mutation(
            "insert Shift s { s.id = one.id; s.name = one.name } returning s |"
        );

        await Assert.That(afterReturning).Contains("order by");
        await Assert.That(afterOrder).Contains("by");
        await Assert.That(afterOrderBy).IsEquivalentTo(["row"]);
        await Assert.That(plainInsert).DoesNotContain("order by");
    }

    [Test]
    public async Task Else_offers_update_discard_and_keep()
    {
        var actions = Mutation(
            "insert Shift s from row in shifts matched by s.id { s.id = row.id; s.name = row.name } else |"
        );

        await Assert.That(actions).Contains("keep");
        await Assert.That(actions).Contains("discard");
        await Assert.That(actions).Contains("update");
    }

    [Test]
    public async Task A_collection_with_a_table_is_offered_by_its_name_alone_in_a_shape()
    {
        const string File = """
            module shop

            record Stop { label: String }

            entity Caller {
              id: Int @primary
              tags: Set<String>(table: "caller_tags")
              stops: Map<String, Stop>(table: "caller_stops")
            }

            query caller(id: Int) {
              from c in Caller
              where c.id == id
              select c { id; | }
            }
            """;

        var items = Asked.At(File).Items;
        var tags = items.Single(x => x.Label == "tags");
        var stops = items.Single(x => x.Label == "stops");

        await Assert.That(tags.Text).IsEqualTo("tags");
        await Assert.That(tags.Snippet).IsNull();
        await Assert.That(stops.Text).IsEqualTo("stops");
        await Assert.That(stops.Snippet).IsNull();
    }

    [Test]
    [Arguments("insert Shift s from row in shifts { s.id = row.|")]
    [Arguments("insert Shift s { s.id = one.|")]
    [Arguments("update Shift s where s.id == one.|")]
    public async Task The_members_of_the_record_are_offered_after_it(string body)
    {
        await Assert.That(Mutation(body)).IsEquivalentTo(["id", "name", "note"]);
    }

    [Test]
    public async Task A_member_of_a_record_is_offered_the_entities_that_it_can_hold()
    {
        const string File = """
            module shop

            entity Venue { tenant: Int; id: Int; rules { primary(tenant, id) } }

            entity Hall { id: Int @primary }

            entity Bare { label: String }

            record Booking { at: |
            """;

        var labels = Asked.Labels(
            File,
            "module shop\nentity Room { tenant: Int; id: Int; rules { primary(tenant, id) } }",
            "module other\nentity Wing { tenant: Int; id: Int; rules { primary(tenant, id) } }\nentity Desk { id: Int @primary }",
            "module one\nentity Bay { tenant: Int; id: Int; rules { primary(tenant, id) } }",
            "module two\nentity Bay { tenant: Int; id: Int; rules { primary(tenant, id) } }"
        );

        await Assert
            .That(labels)
            .Contains("Venue")
            .And.Contains("Room")
            .And.Contains("Wing")
            .And.Contains("Hall")
            .And.Contains("Desk");

        await Assert.That(labels).DoesNotContain("Bare").And.DoesNotContain("Bay");
    }

    [Test]
    public async Task After_a_module_a_record_member_is_offered_keyed_entities_and_scalars_alone()
    {
        const string File = "module shop\nrecord Booking { at: one.| }";

        var labels = Asked.Labels(
            File,
            "module one\nscalar Code extending String\n"
                + "entity Bay { t: Int; id: Int; rules { primary(t, id) } }\n"
                + "entity Hall { id: Int @primary }\n"
                + "entity Bare { label: String }\n"
                + "record Note { text: String }\n"
                + "trait Named { name: String }",
            "module two\nscalar Code extending String\nentity Bay { t: Int; id: Int; rules { primary(t, id) } }"
        );

        await Assert.That(labels).IsEquivalentTo(["Bay", "Code", "Hall"]);

        var none = Asked.Labels(
            File,
            "module one\nentity Bare { label: String }\nfunction slug(v: String): String = \"lower\""
        );

        await Assert.That(none).IsEmpty();
    }

    [Test]
    [Arguments("legs: List<|", true)]
    [Arguments("legs: List<|>(table: \"legs\"); }", true)]
    [Arguments("legs: List<|>; }", false)]
    [Arguments("legs: Set<|>(table: \"legs\"); }", false)]
    public async Task A_record_is_offered_as_the_element_of_a_collection_with_a_table(
        string member,
        bool isOffered
    )
    {
        var labels = Asked.Labels(Shop + "entity Route { id: Int @primary; " + member);

        await Assert.That(labels.Contains("NewShift")).IsEqualTo(isOffered);
    }

    // A table of its own holds no entity, which the collection of one may be until 'table:' is written.
    [Test]
    [Arguments("legs: List<|", true)]
    [Arguments("legs: Set<|>(key: id); }", true)]
    [Arguments("legs: List<|>(table: \"legs\"); }", false)]
    [Arguments("legs: Set<|>(table: \"legs\"); }", false)]
    public async Task An_entity_is_not_offered_as_the_element_of_a_collection_with_a_table(
        string member,
        bool isOffered
    )
    {
        var labels = Asked.Labels(
            Shop + "entity Leg { id: Int @primary } entity Route { id: Int @primary; " + member
        );

        await Assert.That(labels.Contains("Leg")).IsEqualTo(isOffered);
    }

    // The name means the keyless entity of this module, so the record of the other is not written by it.
    [Test]
    public async Task A_record_of_another_module_is_not_offered_under_a_name_that_means_something_here()
    {
        var labels = Asked.Labels(
            "module shop\nentity Note { text: String }\nmutation m(note: |",
            "module rack\nrecord Note { text: String }\nrecord Label { text: String }"
        );

        await Assert.That(labels).Contains("Label").And.DoesNotContain("Note");
    }

    private static IReadOnlyList<string> Mutation(string body) =>
        Asked.Labels(Shop + Inserting + body + " }");

    // The record serves every file of its module, and so does what may be said of a collection of it.
    [Test]
    public async Task The_table_is_offered_for_a_record_of_another_file()
    {
        var labels = Asked.Labels(
            "module shop\nentity Route { id: Int @primary; legs: List<Leg>(|",
            "module shop\nrecord Leg { day: Int }"
        );

        await Assert.That(labels).Contains("table").And.DoesNotContain("owner");
    }

    // No member of one that may be missing is read (ORM441).
    [Test]
    public async Task No_member_of_a_record_that_may_be_missing_is_offered()
    {
        var labels = Asked.Labels(
            Shop + "mutation add(one: NewShift?) { insert Shift s { s.name = one.|"
        );

        await Assert.That(labels).DoesNotContain("name");
    }

    // A collection with a table holds a record of its module that holds no key.
    [Test]
    public async Task A_record_that_no_table_holds_is_not_offered_as_the_element()
    {
        var labels = Asked.Labels(
            "module shop\nrecord Leg { day: Int }\nentity Route { id: Int @primary; legs: List<|",
            "module shop\nentity Venue { t: Int; id: Int; rules { primary(t, id) } }\nrecord Booked { venue: Venue }",
            "module rack\nrecord Label { text: String }"
        );

        await Assert.That(labels).Contains("Leg");
        await Assert.That(labels).DoesNotContain("Label").And.DoesNotContain("Booked");
    }
}
