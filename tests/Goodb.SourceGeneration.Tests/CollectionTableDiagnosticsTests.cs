using System;
using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What a collection with a table of its own (048) cannot be, or cannot do, is a build error.</summary>
public sealed class CollectionTableDiagnosticsTests
{
    private const string Schema = """
        module app
        entity Product {
          id: Long @primary
          name: String
          tags: Set<String>(table: "product_tags")
          steps: List<String>(table: "product_steps")
          titles: Map<String, String>(table: "product_titles")
          marks: Set<LocalDateTime>(table: "product_marks")
        }
        entity Bay {
          shop: Int
          code: String
          labels: Set<String>(table: "bay_labels")

          rules {
            primary(shop, code)
          }
        }
        entity Box {
          id: Long @primary
          bay: Bay
        }
        """;

    [Test]
    [Arguments(
        "insert Product p { p.id = id; p.name = text; p.tags += text }",
        "insert has no row"
    )]
    [Arguments("update Product p where p.id == id set { p.titles += text }", "set an item with")]
    [Arguments("update Product p where p.id == id set { p.tags[text] = text }", "only a Map")]
    [Arguments("update Product p where p.id == id set { p.tags = text }", "ORM058")]
    [Arguments("update Product p where p.id == id set { p.steps = set }", "Set<String>")]
    [Arguments(
        "insert Product p matched by p.id { p.id = id; p.name = text; p.tags = set } else discard",
        "matched by"
    )]
    [Arguments(
        "update Product p where p.id == id set { p.name = text } returning one p.tags",
        "tags"
    )]
    [Arguments("delete Product p where p.id == id returning one p.tags", "tags")]
    public async Task A_write_that_cannot_be_is_refused(string statement, string said)
    {
        var diagnostics = Filled.Diagnostics(
            Schema,
            $"mutation m(id: Long, text: String, set: Set<String>) {{ {statement} }}"
        );

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert.That(string.Join('\n', diagnostics)).Contains(said);
    }

    [Test]
    [Arguments("x: Bag<String>(table: \"t\");", "ORM411")]
    [Arguments("x: Set<Json>(table: \"t\");", "ORM330")]
    [Arguments("x: Set<Entity>(table: \"t\");", "ORM412")]
    [Arguments("x: Set<String>(table: t);", "ORM410")]
    [Arguments("x: Set<String>(table: \"t\", key: \"k\");", "ORM410")]
    [Arguments("x: Set<String>(table: \"t\", value: \"entity_id\");", "ORM")]
    public async Task A_declaration_that_cannot_be_is_refused(string member, string id)
    {
        var diagnostics = Filled.Diagnostics(
            $"module app; entity Entity {{ id: Long @primary; {member} }}",
            "query q() { from p in Entity select p { id } }"
        );

        await Assert.That(string.Join('\n', diagnostics)).Contains(id);
    }

    // A table of a collection of values gives an item no C# type of the user (045) and no column type (044), as a
    // collection in a column does. The members of a record take both.
    [Test]
    [Arguments("x: Set<Email>(table: \"t\");", "ORM396")]
    [Arguments("x: List<Email>(table: \"t\");", "ORM396")]
    [Arguments("x: Map<Email, Int>(table: \"t\");", "ORM396")]
    [Arguments("x: Map<Int, Email>(table: \"t\");", "ORM396")]
    [Arguments("x: Set<Code>(table: \"t\");", "ORM393")]
    [Arguments("x: Map<Code, Int>(table: \"t\");", "ORM393")]
    public async Task A_type_of_its_own_is_no_item_of_a_table(string member, string id)
    {
        var diagnostics = Filled.Diagnostics(
            "module app; scalar Email extending String @csharp(\"Domain.Email\"); "
                + "scalar Code extending String @postgres::column_type(\"citext\"); "
                + "postgres::extension citext; "
                + $"entity Entity {{ id: Long @primary; {member} }}",
            ""
        );

        await Assert.That(string.Join('\n', diagnostics)).Contains(id);
        await Assert.That(string.Join('\n', diagnostics)).DoesNotContain("CS");
    }

    // One item of a map is read by its key from a column (047), and of entities; a table of values is neither.
    [Test]
    [Arguments("select { x = p.titles[\"en\"] }")]
    [Arguments("select { x = p.titles[\"en\"]?.value }")]
    [Arguments("where p.titles[\"en\"]?.value == \"a\" select p")]
    [Arguments("let t = p.titles[\"en\"]; select { x = t?.value }")]
    [Arguments("where p.titles[\"en\"] is null select p")]
    [Arguments("select { x = p.titles[\"en\"] is not null }")]
    public async Task One_item_of_a_map_with_a_table_is_not_read_by_its_key(string body)
    {
        var diagnostics = Filled.Diagnostics(Schema, $"query q() {{ from p in Product {body} }}");

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert.That(diagnostics[0]).StartsWith("ORM405");
        await Assert.That(diagnostics[0]).Contains("a table of its own");
    }

    // `from:` (047) reads a member of the rows of an entity, which a table of values is no member of.
    [Test]
    public async Task The_values_of_a_table_are_not_read_from_the_entity()
    {
        var diagnostics = Filled.Diagnostics(
            "module app; entity Owner { id: Long @primary; all: Set<String>(from: Item, value: tags) } "
                + "entity Item { id: Long @primary; owner: Owner; tags: Set<String>(table: \"t\") }",
            "query q() { from p in Owner select p { all } }"
        );

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert.That(diagnostics[0]).StartsWith("ORM");
    }

    [Test]
    [Arguments("street: String @primary;", "ORM413")]
    [Arguments("street: String @unique;", "ORM413")]
    [Arguments("street: Int @generated;", "ORM413")]
    [Arguments("street: String @default(\"a\");", "ORM413")]
    [Arguments("tags: Set<String>;", "ORM413")]
    [Arguments("tags: List<String>(table: \"t\");", "ORM413")]
    [Arguments("owner: Entity;", "ORM414")]
    [Arguments("", "ORM413")]
    [Arguments("position: Int;", "ORM413")]
    [Arguments("street: Address;", "ORM")]
    public async Task A_record_declares_values_only(string member, string id)
    {
        var diagnostics = Record(
            $"record Address {{ {member} }}",
            "x: List<Address>(table: \"t\");"
        );

        await Assert.That(string.Join('\n', diagnostics)).Contains(id);
    }

    [Test]
    [Arguments("x: Address;", "ORM414")]
    [Arguments("x: List<Address>;", "ORM414")]
    [Arguments("x: Set<Address>(table: \"t\");", "ORM414")]
    [Arguments("x: List<Address>(table: \"t\", value: \"v\");", "ORM410")]
    public async Task A_record_is_for_a_list_or_a_map_with_a_table(string member, string id)
    {
        var diagnostics = Record("record Address { street: String }", member);

        await Assert.That(string.Join('\n', diagnostics)).Contains(id);
    }

    // The word of the design that was never released (055).
    [Test]
    public async Task A_struct_is_refused_and_record_is_named()
    {
        var diagnostics = Record(
            "struct Address { street: String; }",
            "x: List<Address>(table: \"t\");"
        );
        var said = string.Join('\n', diagnostics);

        await Assert.That(diagnostics.Count).IsEqualTo(1);
        await Assert.That(said).Contains("ORM440");
        await Assert.That(said).Contains("'record'");
    }

    // 'record' starts a declaration only where one does, and is a name everywhere else.
    [Test]
    public async Task A_member_and_a_parameter_are_named_record()
    {
        var diagnostics = Filled.Diagnostics(
            "module app; entity E { id: Long @primary; record: String; struct: String }",
            "query q(record: String) { from e in E where e.record == record select e }"
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    public async Task A_record_takes_no_annotation_and_one_name()
    {
        var annotated = Record("@table(\"a\") record Address { street: String }", "");
        var twice = Record("record A { s: String } record A { s: String }", "");

        await Assert.That(string.Join('\n', annotated)).Contains("ORM413");
        await Assert.That(string.Join('\n', twice)).Contains("more than once");
    }

    // The reference of an item to its owner is named after the owner, as what orders its items may be.
    [Test]
    [Arguments("Position", "List<String>")]
    [Arguments("Key", "Map<String, String>")]
    [Arguments("Value", "Set<String>")]
    public async Task An_owner_named_as_a_member_of_the_table_is_refused(string owner, string type)
    {
        var schema = $"module app; entity {owner} {{ id: Long @primary; x: {type}(table: \"t\") }}";
        var said = string.Join('\n', Filled.Diagnostics(schema, ""));

        await Assert.That(said).Contains("ORM416");
        await Assert.That(said).DoesNotContain("ORM036");
    }

    [Test]
    public async Task A_record_of_two_files_has_a_name_of_its_own()
    {
        var diagnostics = Filled.DiagnosticsOfTwoFiles(
            "module app; record A { s: String }",
            "record A { s: String }"
        );

        await Assert.That(string.Join('\n', diagnostics)).Contains("ORM131");
    }

    // The file that writes the former word says nothing but that, and another finds its record all the same (055).
    [Test]
    public async Task A_struct_of_another_file_is_read_as_a_record()
    {
        var diagnostics = Filled.DiagnosticsOfTwoFiles(
            "module app; struct A { s: String; }",
            "entity E { id: Long @primary; items: List<A>(table: \"items\") }"
        );

        await Assert.That(diagnostics.Count).IsEqualTo(1);
        await Assert.That(string.Join('\n', diagnostics)).Contains("ORM440");
    }

    // A unit names a record by its module and name, whatever the folder of the file.
    [Test]
    public async Task A_record_of_two_folders_of_a_module_has_a_name_of_its_own()
    {
        var diagnostics = Filled.DiagnosticsOfSchemas(
            ("schema/app.goql", "module app; record A { s: String }"),
            ("other/app.goql", "module app; record A { n: Int }")
        );

        await Assert.That(string.Join('\n', diagnostics)).Contains("ORM131");
    }

    [Test]
    [Arguments("alias A = String")]
    [Arguments("trait A { t: String }")]
    public async Task A_name_that_a_record_has_is_said_to_be_a_record(string declaration)
    {
        var said = string.Join('\n', Record("record A { s: String } " + declaration, ""));

        await Assert.That(said).Contains("a record");
        await Assert.That(said).DoesNotContain("an entity");
    }

    // Its members are those of a record, whether or not a collection uses it.
    [Test]
    [Arguments("record Address { address: String }", "ORM115")]
    [Arguments("record A { equals: String }", "ORM115")]
    [Arguments("record B { a: String; a: Int }", "ORM028")]
    public async Task A_member_of_a_record_has_a_name_that_a_record_takes(
        string declared,
        string id
    )
    {
        var said = string.Join('\n', Record(declared, ""));

        await Assert.That(said).Contains(id);
        await Assert.That(said).DoesNotContain("CS8785");
    }

    // SQLite joins at most 64 tables, and each member of the items is a list that a write joins.
    [Test]
    [Arguments(63, false)]
    [Arguments(64, true)]
    public async Task A_record_has_no_more_members_than_a_database_joins(
        int members,
        bool isRefused
    )
    {
        var declared = string.Concat(Enumerable.Range(0, members).Select(x => $"m{x}: Int; "));
        var said = string.Join(
            '\n',
            Record($"record A {{ {declared}}}", "items: List<A>(table: \"items\");")
        );

        await Assert.That(said.Contains("ORM413", StringComparison.Ordinal)).IsEqualTo(isRefused);
    }

    [Test]
    public async Task The_statements_over_a_record_compile()
    {
        const string Declared = """
            module app
            record Line {
              label: String @max_length(10)
              amount: Decimal?
              at: LocalDateTime?
              seen: DateTime
            }
            entity Order {
              id: Long @primary
              lines: List<Line>(table: "order_lines")
              named: Map<Int, Line>(table: "order_named")
            }
            """;

        const string Units = """
            mutation add(id: Long, lines: List<Line>, named: Map<Int, Line>) {
              insert Order o { o.id = id; o.lines = lines; o.named = named }
            }
            mutation change(id: Long, line: Line, lines: List<Line>, key: Int) {
              update Order o where o.id == id set { o.lines -= line; o.named[key] = line }
            }
            mutation forget(id: Long, lines: List<Line>) {
              update Order o where o.id == id set { o.lines -= lines; o.named -= 1 }
            }
            mutation append(id: Long, line: Line, lines: List<Line>) {
              update Order o where o.id == id set { o.lines += line }
            }
            query with_line(line: Line) {
              from o in Order
              where line in o.lines
              select o { id; lines; named }
            }
            query labelled(label: String) {
              from o in Order
              where any(from x in o.lines where x.label == label)
              select o { id; lines: { label } }
            }
            """;

        await Assert.That(Filled.Diagnostics(Declared, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Declared, Units)).IsEmpty();
    }

    private static string[] Record(string declared, string member) =>
        Filled.Diagnostics(
            $"module app; {declared} entity Entity {{ id: Long @primary; {member} }}",
            "query q() { from p in Entity select p { id } }"
        );

    // PostgreSQL has no equality for 'json', which is what keeps the text as it was written (020).
    [Test]
    [Arguments("mutation u(n: N) { update E e where e.id == 1 set { e.items -= n } }")]
    [Arguments("mutation u(n: List<N>) { update E e where e.id == 1 set { e.items -= n } }")]
    [Arguments("query u(n: N) { from e in E where n in e.items select e { id } }")]
    public async Task An_item_with_exact_json_is_not_compared(string unit)
    {
        var said = Filled.Diagnostics(
            "module app; record N { raw: JsonText } entity E { id: Long @primary; items: List<N>(table: \"t\") }",
            unit
        );

        await Assert.That(string.Join('\n', said)).Contains("JsonText");
    }

    [Test]
    public async Task The_statements_compile()
    {
        const string Units = """
            mutation add(id: Long, name: String, tags: Set<String>, steps: List<String>, at: LocalDateTime) {
              with first = (insert Product p { p.id = id; p.name = name; p.tags = tags; p.steps = steps } returning p.id)
              update Product p where p.id == first set { p.marks += at; p.titles[name] = "a"; p.tags -= "b" }
            }
            mutation replace(id: Long, titles: Map<String, String>, marks: Set<LocalDateTime>, steps: List<String>) {
              update Product p where p.id == id set { p.titles = titles; p.marks = marks; p.steps = steps }
              returning one p
            }
            mutation push(id: Long, class: Set<String>) {
              update Product p where p.id == id set { p.tags += class; p.name = "n" }
              returning one p.name
            }
            mutation copy(shop: Int, code: String, labels: Set<String>, id: Long, name: String) {
              with bay = (insert Bay b { b.shop = shop; b.code = code; b.labels = labels })
              with given = (insert Product p { p.id = id; p.name = name; p.tags = labels } returning p.name)
              with box = (insert Box x { x.id = id; x.bay = bay })
              update Product p where p.id == id set { p.tags += given; p.titles[given] = given }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();
    }
}
