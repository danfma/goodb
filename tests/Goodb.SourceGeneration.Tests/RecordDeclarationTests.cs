using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What a <c>record</c> takes from a trait, and what a member of it may be (055).</summary>
public sealed class RecordDeclarationTests
{
    private const string Venue =
        "entity Venue { tenant_id: Uuid; id: Uuid; rules { primary(tenant_id, id) } } "
        + "entity Person { id: Uuid @primary } "
        + "entity Bare { label: String } ";

    [Test]
    public async Task A_record_takes_the_members_of_a_trait()
    {
        var generated = Filled.Generated(
            "module app; trait Named { name: String } record NewShift extending Named { id: Uuid }",
            ""
        );

        await Assert
            .That(generated)
            .Contains("record NewShift(string Name, global::System.Guid Id)");
    }

    [Test]
    [Arguments("entity E { id: Long @primary }", "E")]
    [Arguments("abstract entity E { id: Long @primary }", "E")]
    [Arguments("record E { id: Long }", "E")]
    public async Task A_record_extends_traits_alone(string declared, string extended)
    {
        var diagnostics = Filled.Diagnostics(
            $"module app; {declared} record R extending {extended} {{ n: Int; }}"
        );

        await Assert.That(diagnostics).IsNotEmpty();
    }

    [Test]
    public async Task A_member_holds_a_single_or_composite_key_as_its_key_type()
    {
        const string Declared =
            "module app; "
            + Venue
            + "record NewShift { venue: Venue; other: Venue?; person: Person }";

        await Assert.That(Filled.Diagnostics(Declared)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Declared, "")).IsEmpty();
        await Assert
            .That(Filled.Generated(Declared, ""))
            .Contains("record NewShift(VenueKey Venue, VenueKey? Other, PersonKey Person)");
    }

    [Test]
    [Arguments("owner: Bare;", "ORM633")]
    [Arguments("venues: Set<Venue>(owner: x);", "ORM413")]
    [Arguments("owner: Missing;", "ORM")]
    public async Task A_member_is_a_value_or_an_entity_key(string member, string id)
    {
        var diagnostics = Filled.Diagnostics($"module app; {Venue} record R {{ {member} }}");

        await Assert.That(string.Join('\n', diagnostics)).Contains(id);
        await Assert.That(string.Join('\n', diagnostics)).DoesNotContain("CS8785");
    }

    // A record has no 'rules' block to move an index to: what is told is that it takes none (039).
    [Test]
    [Arguments("tags: Set<String> @index(where: x > 1);")]
    [Arguments("tags: Set<String> @postgres::index(include: (x));")]
    public async Task A_collection_of_a_record_takes_no_index(string member)
    {
        var diagnostics = string.Join(
            '\n',
            Filled.Diagnostics($"module app; record R {{ {member} }}")
        );

        await Assert.That(diagnostics).Contains("ORM413");
        await Assert.That(diagnostics).DoesNotContain("ORM624");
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
            ("schema/a.goql", "module app; record Line { label: String }"),
            (
                "schema/b.goql",
                "module app; entity Order { id: Long @primary; lines: List<Line>(table: \"t\") }"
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
                "module a; entity Venue { t: Int; id: Int; rules { primary(t, id) } } record Booking { venue: Venue }"
            ),
            (
                "schema/b.goql",
                "module b; entity Venue { x: Int; y: Int; rules { primary(x, y) } } "
                    + "entity Slot { id: Int @primary; venue: a.Venue } "
                    + "mutation m(one: Booking) { insert Slot s { s.id = 1; s.venue = one.venue } }"
            ),
        ];

        var generated = Filled.GeneratedOfSchemas(files);

        await Assert.That(Filled.DiagnosticsOfSchemas(files)).IsEmpty();
        await Assert.That(generated).Contains("one.Venue.Id").And.DoesNotContain("one.Venue.X");
    }

    // What another declaration extends changes nothing: the trait of a record is in its file.
    [Test]
    [Arguments("module app")]
    [Arguments("module app; entity E extending Named { id: Int @primary }")]
    public async Task A_record_takes_no_trait_of_another_file(string beside)
    {
        var diagnostics = Filled.DiagnosticsOfSchemas(
            ("schema/a.goql", "module app; trait Named { name: String }"),
            ("schema/b.goql", "module app; record R extending Named { id: Int }"),
            ("schema/c.goql", beside)
        );

        await Assert.That(string.Join('\n', diagnostics)).Contains("ORM034");
    }

    // The word starts a declaration before a name alone, so a schema that has it as a name builds as it did.
    [Test]
    [Arguments(
        "module record; entity Record { id: Int @primary; note: String } entity E { id: Int @primary; record: Record }"
    )]
    [Arguments(
        "module app; scalar record extending String; entity E { id: Int @primary; r: record }"
    )]
    [Arguments("module app; alias record = String; entity E { id: Int @primary; record: record }")]
    [Arguments(
        "module app; trait record { note: String } entity E extending record { id: Int @primary }"
    )]
    [Arguments(
        "module app; session record: Int; entity E { id: Int @primary; n: Int @default(session::record) }"
    )]
    [Arguments(
        "module app; function record(): String = \"record\"; entity E { id: Int @primary; n: String @default(record()) }"
    )]
    public async Task A_schema_that_has_the_word_as_a_name_builds(string schema)
    {
        await Assert.That(Filled.Diagnostics(schema)).IsEmpty();
        await Assert.That(Filled.CompileErrors(schema, string.Empty)).IsEmpty();
    }

    [Test]
    [Arguments("query record(record: Int) { from r in Record where r.id == record select r }")]
    [Arguments("query all() { from record in Record order by record.note select record }")]
    [Arguments("query all() { from r in Record let record = r.note; select { record } }")]
    [Arguments(
        "mutation m(id: Int) { with record = (insert Record r { r.id = id; r.note = \"a\" }); insert E e { e.id = id; e.record = record } }"
    )]
    [Arguments("mutation record(id: Int) { delete Record record where record.id == id }")]
    [Arguments("group record { query all() { from r in Record select r } }")]
    public async Task A_unit_that_has_the_word_as_a_name_builds(string unit)
    {
        const string schema =
            "module app; entity Record { id: Int @primary; note: String } entity E { id: Int @primary; record: Record }";

        await Assert.That(Filled.Diagnostics(schema, unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(schema, unit)).IsEmpty();
    }

    // 049, 055: a record in one file refers to an entity in another file of its module, in either file order.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_record_refers_to_a_composite_key_entity_in_another_file_in_either_order(
        bool reversed
    )
    {
        var a = (
            "schema/a.goql",
            "module app; record NewShift { venue: Venue; other: Venue? } "
                + "entity Slot { id: Int @primary; venue: Venue } "
                + "mutation add_slots(items: List<NewShift>) { insert Slot s from row in items { s.id = 1; s.venue = row.venue } }"
        );

        var b = (
            "schema/b.goql",
            "module app; entity Venue { tenant_id: Uuid; id: Uuid; rules { primary(tenant_id, id) } }"
        );

        (string, string)[] files = reversed ? [b, a] : [a, b];

        await Assert.That(Filled.DiagnosticsOfSchemas(files)).IsEmpty();
        await Assert.That(CompileErrors(files)).IsEmpty();

        await Assert
            .That(Filled.GeneratedOfSchemas(files))
            .Contains("record NewShift(VenueKey Venue, VenueKey? Other)");
    }

    // Same module in different folders (different C# namespaces) qualifies the key type so C# compiles.
    [Test]
    public async Task A_record_in_another_folder_qualifies_the_key_type_of_its_module()
    {
        (string, string)[] files =
        [
            ("schema/records/a.goql", "module app; record NewShift { venue: Venue }"),
            (
                "schema/venues/b.goql",
                "module app; entity Venue { t: Int; id: Int; rules { primary(t, id) } }"
            ),
        ];

        await Assert.That(Filled.DiagnosticsOfSchemas(files)).IsEmpty();
        await Assert.That(CompileErrors(files)).IsEmpty();

        await Assert
            .That(Filled.GeneratedOfSchemas(files))
            .Contains("record NewShift(global::Schema.Venues.App.VenueKey Venue)");
    }

    // 049: a record refers to an entity of another module, with and without 'module.'.
    [Test]
    [Arguments("other.Venue")]
    [Arguments("Venue")]
    public async Task A_record_refers_to_an_entity_of_another_module(string written)
    {
        (string, string)[] files =
        [
            (
                "schema/other.goql",
                "module other; entity Venue { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } }"
            ),
            (
                "schema/app.goql",
                $"module app; record NewShift {{ venue: {written} }} "
                    + "entity Slot { id: Int @primary; venue: other.Venue } "
                    + "mutation add_slots(items: List<NewShift>) { insert Slot s from row in items { s.id = 1; s.venue = row.venue } }"
            ),
        ];

        await Assert.That(Filled.DiagnosticsOfSchemas(files)).IsEmpty();
        await Assert.That(CompileErrors(files)).IsEmpty();

        await Assert
            .That(Filled.GeneratedOfSchemas(files))
            .Contains("record NewShift(global::Schema.Other.VenueKey Venue)")
            .And.Contains("x.Venue.TenantId")
            .And.Contains("x.Venue.Id");
    }

    // 049: a trait-backed entity, a scalar with converter, and a key with converter in other files all work.
    [Test]
    public async Task A_record_refers_to_a_trait_backed_entity_and_a_converted_key_in_other_files()
    {
        (string, string)[] files =
        [
            (
                "schema/types.goql",
                "module shared; "
                    + "scalar TenantId extending Uuid @csharp(\"Domain.TenantId\", converter: \"App.TenantIdConverter\"); "
                    + "scalar Label extending String @max_length(40); "
                    + "trait Scoped { tenant_id: TenantId }"
            ),
            (
                "schema/venues.goql",
                "module app; entity Venue extending shared.Scoped { id: Int; rules { primary(tenant_id, id) } }"
            ),
            (
                "schema/records.goql",
                "module app; record NewShift { label: shared.Label; venue: Venue } "
                    + "entity Slot { id: Int @primary; label: shared.Label; venue: Venue } "
                    + "mutation add_slots(items: List<NewShift>) { insert Slot s from row in items { s.id = 1; s.label = row.label; s.venue = row.venue } }"
            ),
        ];

        var generated = Filled.GeneratedOfSchemas(files);

        await Assert.That(Filled.DiagnosticsOfSchemas(files)).IsEmpty();

        await Assert
            .That(generated)
            .Contains("record NewShift(string Label, VenueKey Venue)")
            .And.Contains("global::App.TenantIdConverter.ToDatabase");
    }

    // 049: an ambiguous entity or scalar of two other modules is ORM043, never ORM002.
    [Test]
    [Arguments(
        "module one; entity Venue { t: Int; id: Int; rules { primary(t, id) } }",
        "module two; entity Venue { t: Int; id: Int; rules { primary(t, id) } }",
        "venue: Venue;",
        "venue: two.Venue;"
    )]
    [Arguments(
        "module one; scalar Code extending String",
        "module two; scalar Code extending String @max_length(3)",
        "code: Code;",
        "code: two.Code;"
    )]
    public async Task An_ambiguous_type_in_a_record_member_is_ORM043_and_qualification_resolves_it(
        string one,
        string two,
        string ambiguous,
        string qualified
    )
    {
        var problems = Filled.DiagnosticsOfSchemas(
            ("schema/one.goql", one),
            ("schema/two.goql", two),
            ("schema/app.goql", $"module app; record R {{ {ambiguous} }}")
        );

        await Assert.That(problems.Count).IsEqualTo(1);
        await Assert.That(problems[0]).Contains("ORM043").And.DoesNotContain("ORM002");

        var resolved = Filled.DiagnosticsOfSchemas(
            ("schema/one.goql", one),
            ("schema/two.goql", two),
            ("schema/app.goql", $"module app; record R {{ {qualified} }}")
        );

        await Assert.That(resolved).IsEmpty();
    }

    // A keyless entity, record, trait or abstract entity in another file gets its own diagnostic, not ORM002.
    [Test]
    [Arguments("module app; entity Bare { label: String }", "owner: Bare;", "ORM633")]
    [Arguments("module other; entity Bare { label: String }", "owner: other.Bare;", "ORM633")]
    [Arguments("module other; entity Bare { label: String }", "owner: Bare;", "ORM633")]
    [Arguments("module app; record Inner { x: Int }", "inner: Inner;", "ORM413")]
    [Arguments("module other; record Inner { x: Int }", "inner: other.Inner;", "ORM413")]
    [Arguments("module other; record Inner { x: Int }", "inner: Inner;", "ORM413")]
    [Arguments("module app; trait Named { name: String }", "named: Named;", "ORM324")]
    [Arguments("module other; trait Named { name: String }", "named: other.Named;", "ORM324")]
    [Arguments("module app; abstract entity Base { id: Int @primary }", "item: Base;", "ORM096")]
    [Arguments(
        "module other; abstract entity Base { id: Int @primary }",
        "item: other.Base;",
        "ORM096"
    )]
    public async Task A_refused_target_in_another_file_gets_its_own_diagnostic_instead_of_ORM002(
        string otherFile,
        string member,
        string expectedId
    )
    {
        var problems = Filled.DiagnosticsOfSchemas(
            ("schema/other.goql", otherFile),
            ("schema/app.goql", $"module app; record R {{ {member} }}")
        );

        await Assert.That(problems.Count).IsEqualTo(1);
        await Assert.That(problems[0]).Contains(expectedId).And.DoesNotContain("ORM002");
    }

    // Own module's record takes precedence over an entity of another module with the same name.
    [Test]
    public async Task A_record_of_the_same_module_shadows_an_entity_of_another_module()
    {
        var problems = Filled.DiagnosticsOfSchemas(
            (
                "schema/other.goql",
                "module other; entity Note { t: Int; id: Int; rules { primary(t, id) } }"
            ),
            ("schema/a.goql", "module app; record Note { text: String }"),
            ("schema/b.goql", "module app; record Holder { note: Note }")
        );

        await Assert.That(problems.Count).IsEqualTo(1);
        await Assert.That(problems[0]).Contains("ORM413");
    }

    // A name that is nowhere stays ORM002, once, at the name.
    [Test]
    [Arguments("Missing")]
    [Arguments("other.Missing")]
    public async Task A_name_that_does_not_exist_stays_ORM002_once(string missing)
    {
        var problems = Filled.DiagnosticsOfSchemas(
            (
                "schema/other.goql",
                "module other; entity Venue { t: Int; id: Int; rules { primary(t, id) } }"
            ),
            ("schema/app.goql", $"module app; record R {{ item: {missing} }}")
        );

        await Assert.That(problems.Count).IsEqualTo(1);
        await Assert.That(problems[0]).Contains("ORM002").And.Contains(missing);
    }

    // Two files whose records and entities refer to each other work in either order.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Two_files_whose_records_and_entities_refer_to_each_other_build(bool reversed)
    {
        var alpha = (
            "schema/alpha.goql",
            "module alpha; "
                + "entity A { t: Int; id: Int; b: beta.B?; rules { primary(t, id) } } "
                + "record ForB { b: beta.B }"
        );

        var beta = (
            "schema/beta.goql",
            "module beta; "
                + "entity B { t: Int; id: Int; a: alpha.A?; rules { primary(t, id) } } "
                + "record ForA { a: alpha.A }"
        );

        (string, string)[] files = reversed ? [beta, alpha] : [alpha, beta];

        await Assert.That(Filled.DiagnosticsOfSchemas(files)).IsEmpty();
        await Assert.That(CompileErrors(files)).IsEmpty();
    }

    private static IReadOnlyList<Microsoft.CodeAnalysis.Diagnostic> CompileErrors(
        (string Path, string Text)[] files
    ) =>
        GeneratedCodeCompilation.Errors(
            [.. files.Select(x => new TestAdditionalText(x.Path, x.Text))],
            string.Empty
        );
}
