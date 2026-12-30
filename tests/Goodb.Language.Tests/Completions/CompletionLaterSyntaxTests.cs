using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

// Feature 039: completion over extensions (043), 'into' on nested objects (046), shared parts and circular keys (040).
public sealed class CompletionLaterSyntaxTests
{
    private const string School = """
        module shop

        entity Student {
            id: Uuid @primary
            tenant_id: Uuid
            name: String

            rules {
              unique(tenant_id, id)
            }
        }

        entity Desk {
            row: Int
            seat: Int

            rules {
              primary(row, seat)
            }
        }

        """;

    private const string Library = """
        module shop

        entity Writer {
            id: Int @primary
            name: String
        }

        entity Book {
            id: Int @primary
            title: String
            writer: Writer
            chapters: Set<Chapter>
        }

        entity Chapter {
            id: Int @primary
            book: Book
            heading: String
        }

        """;

    [Test]
    public async Task An_extension_is_offered_where_a_declaration_stands()
    {
        var start = Asked.Labels("module shop\n|");
        var afterDatabase = Asked.Labels("module shop\npostgres::|");
        var inWord = Asked.Labels("module shop\npostgres::ext| unaccent;");

        await Assert.That(start).Contains("postgres::extension");
        await Assert.That(afterDatabase).IsEquivalentTo(["extension"]);
        await Assert.That(inWord).IsEquivalentTo(["extension"]);
    }

    [Test]
    public async Task An_extension_takes_the_schema_annotation_alone()
    {
        var labels = Asked.Labels("module shop\npostgres::extension unaccent @|;");

        await Assert.That(labels).IsEquivalentTo(["schema"]);
    }

    [Test]
    public async Task Into_is_offered_after_a_nested_object()
    {
        var ofReference = InQuery("from b in Book select b { writer: { name } | }");
        var ofCollection = InQuery("from b in Book select b { chapters: { heading } | title }");
        var deeper = InQuery("from c in Chapter select c { book: { writer: { name } | } }");

        await Assert.That(ofReference).Contains("into").And.Contains("title");
        await Assert.That(ofCollection).Contains("into");
        await Assert.That(deeper).Contains("into");
    }

    // The type of 'into' is of C#, which no file declares.
    [Test]
    public async Task Nothing_is_offered_for_the_type_after_a_nested_into()
    {
        var labels = InQuery("from b in Book select b { writer: { name } into | }");

        await Assert.That(labels).IsEmpty();
    }

    [Test]
    public async Task Into_is_offered_in_a_query_in_parentheses_that_a_member_holds()
    {
        var held = InQuery(
            "from b in Book select { all = (from c in b.chapters select c { heading } |) }"
        );
        var counted = InQuery(
            "from b in Book let n = (from c in b.chapters select c { heading } |); select b"
        );

        await Assert.That(held).Contains("into");
        await Assert.That(counted).DoesNotContain("into");
    }

    [Test]
    public async Task Into_is_not_offered_after_a_nested_object_of_rows_that_no_member_holds()
    {
        var labels = InQuery(
            "from b in Book let n = (from c in b.chapters select c { book: { title } | }); select b"
        );

        await Assert.That(labels).DoesNotContain("into");
    }

    [Test]
    public async Task Into_is_not_offered_where_nothing_is_built()
    {
        var ofRow = InQuery("from b in Book select b |");
        var ofList = InQuery("from b in Book select { b.id; b.title } |");
        var ofMember = InQuery("from b in Book select b { headings: chapters.heading | }");
        var ofShape = InQuery("from b in Book select b { title } |");

        await Assert.That(ofRow).DoesNotContain("into");
        await Assert.That(ofList).DoesNotContain("into");
        await Assert.That(ofMember).DoesNotContain("into");
        await Assert.That(ofShape).Contains("into");
    }

    // Every part of the target's primary key or unconditional uniques is offered in `by (…)` (086).
    [Test]
    public async Task A_shared_part_is_a_member_of_the_target_that_may_be_shared()
    {
        var unique = Asked.Labels(School + Enrollment("Student by (|)"));
        var composite = Asked.Labels(School + Enrollment("Desk by (|)"));
        var second = Asked.Labels(School + Enrollment("Desk by (row shared with tenant_row, |)"));
        var afterPart = Asked.Labels(School + Enrollment("Student by (tenant_id |)"));
        var afterShared = Asked.Labels(School + Enrollment("Student by (tenant_id shared |)"));

        await Assert.That(unique).IsEquivalentTo(["id", "tenant_id"]);
        await Assert.That(composite).IsEquivalentTo(["row", "seat"]);
        await Assert.That(second).IsEquivalentTo(["seat"]);
        await Assert.That(afterPart).IsEquivalentTo(["shared"]);
        await Assert.That(afterShared).IsEquivalentTo(["with"]);
    }

    // '(venue, id)' offers the remaining part 'id' after 'venue shared'.
    [Test]
    public async Task A_shared_part_is_offered_where_the_unique_gives_its_column_by_a_reference()
    {
        const string Venues = """
            module shop

            entity Venue { buffet: Uuid; id: Int; rules { primary(buffet, id) } }

            entity Shift { id: Int @primary; buffet: Uuid; venue: Venue by (buffet shared, id); name: String; rules { unique(venue, id) } }

            """;

        var labels = Asked.Labels(
            Venues
                + "entity Booking { id: Int @primary; buffet: Uuid; venue: Venue by (buffet shared, id); "
                + "shift: Shift by (venue shared, |) }"
        );

        await Assert.That(labels).IsEquivalentTo(["id"]);
    }

    [Test]
    public async Task A_shared_part_is_held_by_a_member_of_the_owner_that_may_hold_it()
    {
        var required = Asked.Labels(School + Enrollment("Student by (tenant_id shared with |)"));
        var optional = Asked.Labels(School + Enrollment("Student? by (tenant_id shared with |)"));

        await Assert.That(required).IsEquivalentTo(["id", "tenant_id"]);
        await Assert.That(optional).IsEquivalentTo(["id", "note", "tenant_id"]);
    }

    [Test]
    public async Task Optional_reference_offers_shared_when_only_an_optional_owner_member_matches()
    {
        const string schema = """
            module shop

            entity Room {
                id: Int @primary
                code: String @unique
            }

            entity Stay {
                id: Int @primary
                room_code: String?
                room: Room? by (code |)
            }
            """;

        var labels = Asked.Labels(schema);

        await Assert.That(labels).IsEquivalentTo(["shared"]);
    }

    [Test]
    public async Task A_member_of_a_key_is_not_offered_an_entity_that_leads_back_to_it()
    {
        const string Booking = """

            entity Booking {
                seat: Seat
                day: Int

                rules {
                  primary(seat, day)
                }
            }
            """;

        var inKey = Asked.Labels(
            "module shop\nentity Seat {\n    row: Int\n    column: |;\n\n    rules {\n      primary(row, column)\n    }\n}"
                + Booking
        );
        var beside = Asked.Labels(
            "module shop\nentity Seat {\n    row: Int\n    column: Int\n    last: |;\n\n    rules {\n      primary(row, column)\n    }\n}"
                + Booking
        );

        await Assert.That(inKey).DoesNotContain("Booking").And.DoesNotContain("Seat");
        await Assert.That(beside).Contains("Booking").And.Contains("Seat");
    }

    [Test]
    public async Task A_collection_of_a_row_that_may_be_missing_is_offered_with_its_question_mark()
    {
        var labels = InQuery(
            "from b in Book left join other in Book on other.id == b.id select { x = (from c in |) }"
        );

        await Assert.That(labels).Contains("b.chapters").And.Contains("other?.chapters");
        await Assert.That(labels).DoesNotContain("other.chapters");
    }

    // A collection inside the elements of a collection is refused (ORM037).
    [Test]
    public async Task No_collection_is_offered_in_the_elements_of_a_collection()
    {
        var outside = InQuery("from c in Chapter select c { book: { | } }");
        var inside = InQuery("from b in Book select b { chapters: { book: { | } } }");

        await Assert.That(outside).Contains("chapters");
        await Assert.That(inside).Contains("title").And.DoesNotContain("chapters");
    }

    [Test]
    public async Task An_alias_of_an_entity_that_leads_back_is_not_offered_either()
    {
        var labels = Asked.Labels(
            "module shop\nalias Held = Booking\nentity Seat {\n    row: Int\n    column: |;\n\n    rules {\n      primary(row, column)\n    }\n}\n"
                + "entity Booking {\n    seat: Seat\n    day: Int\n\n    rules {\n      primary(seat, day)\n    }\n}"
        );

        await Assert.That(labels).DoesNotContain("Held");
    }

    [Test]
    public async Task No_collection_is_offered_in_the_shape_of_a_query_in_parentheses()
    {
        var labels = InQuery("from w in Writer select { all = (from b in Book select b { | }) }");

        await Assert.That(labels).Contains("title").And.DoesNotContain("chapters");
    }

    [Test]
    public async Task Nullable_parameter_is_offered_on_the_left_of_coalesce_in_required_assignment()
    {
        const string Schema = """
            module pricing

            entity Item {
                id: Int @primary
                price: Decimal
            }

            """;

        var beforeCoalesce = Asked.Labels(
            Schema
                + "mutation add(id: Int, amount: Decimal?) { insert Item i { i.id = id; i.price = | ?? 0 } }"
        );

        var plainAssignment = Asked.Labels(
            Schema
                + "mutation add(id: Int, amount: Decimal?) { insert Item i { i.id = id; i.price = | } }"
        );

        await Assert.That(beforeCoalesce).Contains("amount");
        await Assert.That(plainAssignment).DoesNotContain("amount");
    }

    private static IReadOnlyList<string> InQuery(string body) =>
        Asked.Labels(Library + "query q() { " + body + " }");

    private static string Enrollment(string reference) =>
        $$"""
            entity Enrollment {
                id: Uuid @primary
                tenant_id: Uuid
                tenant_row: Int
                note: Uuid?
                label: String
                held: {{reference}}
            }
            """;
}
