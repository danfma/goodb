using System;
using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// Features 048, 049 and 066: a collection with a table where its owner, its record and the names of its types are of
// other modules and other files.
public sealed class CollectionTableModuleTests
{
    private const string Base = """
        module base;

        record Mark { colour: String; }

        abstract entity Labelled {
          marks: List<Mark>(table: "crate_marks");
        }
        """;

    private const string Crate = """
        module app;

        entity Crate extending base.Labelled { id: Int @primary; }

        query crates() { from c in Crate select c { id; marks } }
        """;

    [Test]
    [Arguments("Mark")]
    [Arguments("base.Mark")]
    public async Task A_unit_writes_the_struct_of_a_collection_of_another_module(string written)
    {
        var errors = Compiled(
            ("schema/base.goql", Base),
            ("schema/app.goql", Crate),
            (
                "schema/units.goql",
                $$"""
                module app;

                mutation add(id: Int, marks: List<{{written}}>, mark: {{written}}) {
                  with added = (insert Crate c { c.id = id; c.marks = marks })
                  update Crate c
                  where c.id == id
                  set { c.marks += mark }
                }
                """
            )
        );

        await Assert.That(errors).IsEmpty();
    }

    // A record of the file of the heir is another one, whatever its name.
    [Test]
    public async Task An_inherited_collection_keeps_its_struct_beside_another_of_its_name()
    {
        (string, string)[] files =
        [
            ("schema/base.goql", Base),
            (
                "schema/app.goql",
                Crate
                    + """

                    record Mark { weight: Int; }
                    entity Scale { id: Int @primary; loads: List<Mark>(table: "scale_loads"); }
                    query scales() { from s in Scale select s { id; loads } }
                    """
            ),
        ];

        // The one class that has its SQL for a database, as the class that creates the table asks for it.
        var created = Filled
            .GeneratedOf(files)
            .Single(x => x.Contains("marks_Table_SqlPostgreSql :", StringComparison.Ordinal));

        await Assert.That(Compiled(files)).IsEmpty();
        await Assert.That(created).Contains("colour");
        await Assert.That(created).DoesNotContain("weight");
    }

    // As '+=' takes it: the record may be written with its module.
    [Test]
    [Arguments("Mark")]
    [Arguments("base.Mark")]
    public async Task An_item_of_another_module_is_sought_by_its_struct(string written)
    {
        var errors = Compiled(
            ("schema/base.goql", Base),
            ("schema/app.goql", Crate),
            (
                "schema/units.goql",
                $$"""
                module app;
                query marked(mark: {{written}}) { from c in Crate where c.marks.Contains(mark) select c { id } }
                """
            )
        );

        await Assert.That(errors).IsEmpty();
    }

    [Test]
    [Arguments("c.marks.Contains(mark)")]
    [Arguments("mark in c.marks")]
    public async Task An_item_is_not_sought_by_another_struct_of_its_name(string condition)
    {
        var said = Said(
            ("schema/base.goql", Base),
            ("schema/app.goql", Crate),
            ("schema/own.goql", "module app; record Mark { weight: Int; }"),
            (
                "schema/units.goql",
                $$"""
                module app;
                query marked(mark: Mark) { from c in Crate where {{condition}} select c { id } }
                """
            )
        );

        await Assert.That(said).Contains("ORM065");
    }

    // 'd' would be the value, and the items of 'x' the record.
    [Test]
    public async Task A_struct_does_not_take_the_name_of_a_value_type()
    {
        var said = Said(
            (
                "schema/app.goql",
                "module app; record Decimal { v: String; } "
                    + "entity E { id: Int @primary; d: Decimal; x: List<Decimal>(table: \"t\"); }"
            )
        );

        await Assert.That(said).Contains("ORM413");
        await Assert.That(said).Contains("'Decimal'");
    }

    // A reference that is inherited is to the entity of its module, not to a record of the file of the heir.
    [Test]
    public async Task An_inherited_reference_is_no_struct_of_its_name()
    {
        var said = Said(
            (
                "schema/base.goql",
                "module base; entity Mark { id: Int @primary; } abstract entity Marked { mark: Mark; }"
            ),
            (
                "schema/app.goql",
                "module app; record Mark { weight: Int; } entity Crate extending base.Marked { id: Int @primary; loads: List<Mark>(table: \"t\"); }"
            )
        );

        await Assert.That(said).IsEmpty();
    }

    // The namespace of a file is of its folder, so that the record is not beside the entity that extends.
    [Test]
    public async Task The_record_of_an_inherited_struct_is_that_of_the_folder_that_declares_it()
    {
        var errors = Compiled(
            ("schema/shared/base.goql", Base.Replace("module base;", "module app;")),
            ("schema/app.goql", Crate.Replace("base.Labelled", "Labelled"))
        );

        await Assert.That(errors).IsEmpty();
    }

    [Test]
    public async Task Two_modules_each_have_a_struct_and_an_owner_of_the_same_names()
    {
        const string Module = """
            module NAME;
            record Leg { day: Int; }
            entity Route { id: Int @primary; legs: List<Leg>(table: "NAME_legs"); }
            query NAME_routes() { from r in Route select r { id; legs } }
            mutation NAME_add(id: Int, legs: List<Leg>) { insert Route r { r.id = id; r.legs = legs } }
            """;

        var errors = Compiled(
            ("schema/north.goql", Module.Replace("NAME", "north")),
            ("schema/south.goql", Module.Replace("NAME", "south"))
        );

        await Assert.That(errors).IsEmpty();
    }

    [Test]
    public async Task A_struct_that_two_other_modules_declare_is_written_with_its_module()
    {
        var said = Said(
            ("schema/a.goql", "module a; record Mark { x: Int; }"),
            ("schema/b.goql", "module b; record Mark { y: Int; }"),
            (
                "schema/app.goql",
                "module app; entity E { id: Int @primary; } query q(marks: List<Mark>) { from e in E select e }"
            )
        );

        await Assert.That(said).Contains("ORM043");
    }

    [Test]
    [Arguments("x: List<Mark>(table: \"t\");")]
    [Arguments("x: List<base.Mark>(table: \"t\");")]
    public async Task A_struct_is_of_the_collections_of_its_own_file(string member)
    {
        var said = Said(
            ("schema/base.goql", "module base; record Mark { x: Int; }"),
            ("schema/app.goql", $"module app; entity E {{ id: Int @primary; {member} }}")
        );

        await Assert.That(said).Contains("ORM414");
    }

    [Test]
    [Arguments("x: Set<Operator>(table: \"t\");")]
    [Arguments("x: Set<platform.Operator>(table: \"t\");")]
    [Arguments("x: Map<platform.Operator, Int>(table: \"t\");")]
    public async Task An_entity_of_another_module_is_no_item(string member)
    {
        var said = Said(
            ("schema/platform.goql", "module platform; entity Operator { id: Int @primary; }"),
            ("schema/app.goql", $"module app; entity E {{ id: Int @primary; {member} }}")
        );

        await Assert.That(said).Contains("ORM412");
        await Assert.That(said).DoesNotContain("ORM420");
    }

    [Test]
    public async Task An_entity_is_meant_before_a_struct_of_another_module()
    {
        var said = Said(
            ("schema/base.goql", "module base; record Mark { x: Int; }"),
            (
                "schema/app.goql",
                "module app; entity Mark { id: Int @primary; } "
                    + "entity E { id: Int @primary; x: Set<Mark>(table: \"t\"); }"
            )
        );

        await Assert.That(said).Contains("ORM412");
    }

    // Two sets of roles that are written the same way in a name keep a policy each on the table of the items.
    [Test]
    public async Task Each_set_of_roles_has_its_policy_on_the_table_of_the_items()
    {
        var generated = Filled.Generated(
            "module app; session tenant: Int; "
                + ""
                + ""
                + ""
                + "entity E { id: Int @primary; tenant: Int; x: Set<String>(table: \"t\"); rules { postgres::policy(tenant == session::tenant); postgres::policy(true, to: \"a_b\", name: \"one\"); postgres::policy(true, to: (\"a\", \"b\"), name: \"two\"); } }",
            string.Empty
        );

        await Assert.That(generated).Contains("t_a_b_1_policy");
        await Assert.That(generated).Contains("t_a_b_2_policy");
    }

    [Test]
    [Arguments("Code")]
    [Arguments("platform.Code")]
    public async Task A_scalar_of_another_module_types_an_item(string written)
    {
        var errors = Compiled(
            ("schema/platform.goql", "module platform; scalar Code extending String;"),
            (
                "schema/app.goql",
                $$"""
                module app;
                entity E { id: Int @primary; codes: Map<{{written}}, {{written}}>(table: "t"); }
                query q() { from e in E select e { codes } }
                """
            )
        );

        await Assert.That(errors).IsEmpty();
    }

    [Test]
    [Arguments("x: Set<Code>(table: \"t\");")]
    [Arguments("x: Map<Code, Int>(table: \"t\");")]
    public async Task A_scalar_that_two_other_modules_declare_is_ambiguous(string member)
    {
        var said = Said(
            ("schema/a.goql", "module a; scalar Code extending String;"),
            ("schema/b.goql", "module b; scalar Code extending Int;"),
            ("schema/app.goql", $"module app; entity E {{ id: Int @primary; {member} }}")
        );

        await Assert.That(said).Contains("ORM043");
    }

    // Feature 069: the row of an owner is seen by whoever may select it, which is not whoever may change it.
    [Test]
    [Arguments("", "select")]
    [Arguments("", "insert")]
    [Arguments("", "update")]
    [Arguments("", "delete")]
    [Arguments("inherited", "select")]
    public async Task An_owner_with_a_policy_of_one_command_has_no_collection_with_a_table(
        string place,
        string command
    )
    {
        var policies =
            "@postgres::policy(tenant == session::tenant) "
            + $"@postgres::policy(true, to: \"janitor\", for: \"{command}\") ";

        const string members = "id: Int @primary; tenant: Int; tags: Set<String>(table: \"t\");";

        var entity =
            place == "inherited"
                ? $"{policies} abstract entity A {{ {members} }} entity E extending A {{ }}"
                : $"{policies} entity E {{ {members} }}";

        var said = Said(("schema/app.goql", $"module app; session tenant: Int; {entity}"));

        await Assert.That(said).Contains("ORM552");
        await Assert.That(said).Contains($"for: \"{command}\"");
    }

    // Issue #64: ORM552 offers role-preserving fixes before removing `for:`, and warns that removing `for:` widens the role.
    [Test]
    public async Task The_message_of_ORM552_offers_role_preserving_fixes_before_removing_for()
    {
        var said = Said(
            (
                "schema/app.goql",
                "module app; session tenant: Int; "
                    + "@postgres::policy(tenant == session::tenant) "
                    + "@postgres::policy(true, to: \"janitor\", for: \"delete\") "
                    + "entity E { id: Int @primary; tenant: Int; tags: Set<String>(table: \"t\"); }"
            )
        );

        var withoutTable = said.IndexOf("without 'table:'", StringComparison.Ordinal);

        var asEntity = said.IndexOf(
            "as an entity with policies of its own",
            StringComparison.Ordinal
        );

        var removeFor = said.IndexOf("remove 'for:'", StringComparison.Ordinal);
        var everyCommand = said.IndexOf("every command", StringComparison.Ordinal);

        await Assert.That(said).Contains("ORM552");
        await Assert.That(withoutTable).IsGreaterThan(-1);
        await Assert.That(asEntity).IsGreaterThan(withoutTable);
        await Assert.That(removeFor).IsGreaterThan(asEntity);
        await Assert.That(everyCommand).IsGreaterThan(removeFor);
    }

    // Goodb creates nothing for an external entity, and the table of a collection is one that it makes.
    [Test]
    [Arguments("external entity E { id: Int @primary; tags: Set<String>(table: \"t\"); }")]
    [Arguments(
        "abstract entity A { tags: Set<String>(table: \"t\"); } external entity E extending A { id: Int @primary; }"
    )]
    public async Task An_external_entity_has_no_collection_with_a_table(string declared)
    {
        var said = Said(("schema/app.goql", $"module app; {declared}"));

        await Assert.That(said).Contains("ORM410");
        await Assert.That(said).Contains("external");
    }

    // 066: a default of the database is refused as any other is, since an item is written whole.
    [Test]
    public async Task A_member_of_a_record_takes_no_default_of_a_function()
    {
        var said = Said(
            (
                "schema/app.goql",
                """
                module app;
                function new_code(): String = postgres::"pg_catalog.version", sqlite::"sqlite_version";
                record Mark { code: String @default(new_code()); }
                entity E { id: Int @primary; x: List<Mark>(table: "t"); }
                """
            )
        );

        await Assert.That(said).Contains("ORM413");
        await Assert.That(said.Split("ORM").Length - 1).IsEqualTo(1);
    }

    // The parameter 'v: Venue' could be either (055).
    [Test]
    [Arguments("schema/a.goql", "schema/b.goql")]
    [Arguments("schema/a/x.goql", "schema/b/y.goql")]
    public async Task A_module_does_not_have_a_record_and_an_entity_of_one_name(
        string first,
        string second
    )
    {
        var said = Said(
            (first, "module app; entity Venue { id: Int @primary; }"),
            (second, "module app; record Venue { x: Int; }")
        );

        await Assert.That(said).Contains("ORM131");
        await Assert.That(said.Split("ORM131").Length - 1).IsEqualTo(1);
    }

    [Test]
    public async Task Two_files_of_a_module_do_not_each_declare_a_record_of_one_name()
    {
        var said = Said(
            (
                "schema/a.goql",
                "module app; record Mark { x: Int; } entity A { id: Int @primary; m: List<Mark>(table: \"a\"); }"
            ),
            (
                "schema/b.goql",
                "module app; record Mark { y: Int; } entity B { id: Int @primary; m: List<Mark>(table: \"b\"); }"
            )
        );

        await Assert.That(said).Contains("ORM131");
    }

    private static string Said(params (string Path, string Text)[] files) =>
        string.Join('\n', Filled.DiagnosticsOfSchemas(files));

    private static string Compiled(params (string Path, string Text)[] files) =>
        string.Join(
            '\n',
            Filled
                .DiagnosticsOfSchemas(files)
                .Concat(
                    GeneratedCodeCompilation
                        .Errors(
                            [.. files.Select(x => new TestAdditionalText(x.Path, x.Text))],
                            string.Empty
                        )
                        .Select(x => x.ToString())
                )
        );
}
