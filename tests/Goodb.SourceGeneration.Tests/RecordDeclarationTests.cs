using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What a <c>record</c> takes from a trait, and what a member of it may be (055).</summary>
public sealed class RecordDeclarationTests
{
    private const string Venue =
        "@primary(tenant_id, id) entity Venue { tenant_id: Uuid; id: Uuid; } "
        + "entity Person { id: Uuid @primary; } ";

    [Test]
    public async Task A_record_takes_the_members_of_a_trait()
    {
        var generated = Filled.Generated(
            "module app; trait Named { name: String; } record NewShift extending Named { id: Uuid; }",
            ""
        );

        await Assert
            .That(generated)
            .Contains("record NewShift(string Name, global::System.Guid Id)");
    }

    [Test]
    [Arguments("entity E { id: Long @primary; }", "E")]
    [Arguments("abstract entity E { id: Long @primary; }", "E")]
    [Arguments("record E { id: Long; }", "E")]
    public async Task A_record_extends_traits_alone(string declared, string extended)
    {
        var diagnostics = Filled.Diagnostics(
            $"module app; {declared} record R extending {extended} {{ n: Int; }}"
        );

        await Assert.That(diagnostics).IsNotEmpty();
    }

    [Test]
    public async Task A_member_holds_a_composite_key_as_its_key_type()
    {
        const string Declared =
            "module app; " + Venue + "record NewShift { venue: Venue; other: Venue?; }";

        await Assert.That(Filled.Diagnostics(Declared)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Declared, "")).IsEmpty();
        await Assert
            .That(Filled.Generated(Declared, ""))
            .Contains("record NewShift(VenueKey Venue, VenueKey? Other)");
    }

    [Test]
    [Arguments("owner: Person;", "ORM413")]
    [Arguments("venues: Set<Venue>(owner: x);", "ORM413")]
    [Arguments("owner: Missing;", "ORM")]
    public async Task A_member_is_a_value_or_a_composite_key(string member, string id)
    {
        var diagnostics = Filled.Diagnostics($"module app; {Venue} record R {{ {member} }}");

        await Assert.That(string.Join('\n', diagnostics)).Contains(id);
        await Assert.That(string.Join('\n', diagnostics)).DoesNotContain("CS8785");
    }

    // A table of a collection keeps the values of its items, and no key.
    [Test]
    public async Task A_record_that_holds_a_key_is_no_item_of_a_table()
    {
        var diagnostics = Filled.Diagnostics(
            $"module app; {Venue} record R {{ venue: Venue; }} "
                + "entity E { id: Long @primary; items: List<R>(table: \"t\"); }"
        );

        await Assert.That(string.Join('\n', diagnostics)).Contains("ORM414");
    }

    // A record belongs to its module, over every file of it.
    [Test]
    public async Task A_collection_uses_a_record_of_another_file()
    {
        var diagnostics = Filled.DiagnosticsOfSchemas(
            ("schema/a.goql", "module app; record Line { label: String; }"),
            (
                "schema/b.goql",
                "module app; entity Order { id: Long @primary; lines: List<Line>(table: \"t\"); }"
            )
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    // The entity of a member of a record is that of the module of the record, not of the unit that is given one.
    [Test]
    public async Task The_key_of_a_record_of_another_module_is_that_of_the_entity_beside_it()
    {
        (string, string)[] files =
        [
            (
                "schema/a.goql",
                "module a; @primary(t, id) entity Venue { t: Int; id: Int; } record Booking { venue: Venue; }"
            ),
            (
                "schema/b.goql",
                "module b; @primary(x, y) entity Venue { x: Int; y: Int; } "
                    + "entity Slot { id: Int @primary; venue: a.Venue; } "
                    + "mutation m(one: Booking) { insert Slot s { s.id = 1 s.venue = one.venue } }"
            ),
        ];

        var generated = Filled.GeneratedOfSchemas(files);

        await Assert.That(Filled.DiagnosticsOfSchemas(files)).IsEmpty();
        await Assert.That(generated).Contains("one.Venue.Id").And.DoesNotContain("one.Venue.X");
    }

    // What another declaration extends changes nothing: the trait of a record is in its file.
    [Test]
    [Arguments("module app;")]
    [Arguments("module app; entity E extending Named { id: Int @primary; }")]
    public async Task A_record_takes_no_trait_of_another_file(string beside)
    {
        var diagnostics = Filled.DiagnosticsOfSchemas(
            ("schema/a.goql", "module app; trait Named { name: String; }"),
            ("schema/b.goql", "module app; record R extending Named { id: Int; }"),
            ("schema/c.goql", beside)
        );

        await Assert.That(string.Join('\n', diagnostics)).Contains("ORM034");
    }

    // The word starts a declaration before a name alone, so a schema that has it as a name builds as it did.
    [Test]
    [Arguments(
        "module record; entity Record { id: Int @primary; note: String; } entity E { id: Int @primary; record: Record; }"
    )]
    [Arguments(
        "module app; scalar record extending String; entity E { id: Int @primary; r: record; }"
    )]
    [Arguments("module app; alias record = String; entity E { id: Int @primary; record: record; }")]
    [Arguments(
        "module app; trait record { note: String; } entity E extending record { id: Int @primary; }"
    )]
    [Arguments(
        "module app; session record: Int; entity E { id: Int @primary; n: Int @default(session::record); }"
    )]
    [Arguments(
        "module app; function record(): String = \"record\"; entity E { id: Int @primary; n: String @default(record()); }"
    )]
    public async Task A_schema_that_has_the_word_as_a_name_builds(string schema)
    {
        await Assert.That(Filled.Diagnostics(schema)).IsEmpty();
        await Assert.That(Filled.CompileErrors(schema, string.Empty)).IsEmpty();
    }

    [Test]
    [Arguments("query record(record: Int) { from r in Record where r.id == record select r }")]
    [Arguments("query all() { from record in Record order by record.note select record }")]
    [Arguments("query all() { from r in Record let record = r.note select { record } }")]
    [Arguments(
        "mutation m(id: Int) { with record = (insert Record r { r.id = id r.note = \"a\" }) insert E e { e.id = id e.record = record } }"
    )]
    [Arguments("mutation record(id: Int) { delete Record record where record.id == id }")]
    [Arguments("group record { query all() { from r in Record select r } }")]
    public async Task A_unit_that_has_the_word_as_a_name_builds(string unit)
    {
        const string schema =
            "module app; entity Record { id: Int @primary; note: String; } entity E { id: Int @primary; record: Record; }";

        await Assert.That(Filled.Diagnostics(schema, unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(schema, unit)).IsEmpty();
    }
}
