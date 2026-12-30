using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 090: a new line ends an item in schemas and units (Rules 1 to 9).</summary>
public sealed class LineEndRulesTests
{
    [Test]
    public async Task Schema_and_units_without_semicolons_emit_identical_CSharp_and_SQL()
    {
        const string withSemicolons = """
            module shop;

            session tenant_id: Uuid;
            scalar Code extending String @max_length(20);
            alias Label = String;
            function folded(value: String): String = "lower";

            @table("tb_item")
            entity Item {
              id: Uuid @primary;
              tenant_id: Uuid;
              code: Code @unique;
              label: Label;

              rules {
                unique(tenant_id, code);
                check(code != label);
              }
            }

            query items_by_code(code: Code) {
              from i in Item
              where i.code == code
              select i {
                id;
                label;
              }
            }

            mutation create_item(id: Uuid, tenant_id: Uuid, code: Code, label: Label) {
              insert Item i {
                i.id = id;
                i.tenant_id = tenant_id;
                i.code = code;
                i.label = label;
              }
            }
            """;

        const string withoutSemicolons = """
            module shop

            session tenant_id: Uuid
            scalar Code extending String @max_length(20)
            alias Label = String
            function folded(value: String): String = "lower"

            @table("tb_item")
            entity Item {
              id: Uuid @primary
              tenant_id: Uuid
              code: Code @unique
              label: Label

              rules {
                unique(tenant_id, code)
                check(code != label)
              }
            }

            query items_by_code(code: Code) {
              from i in Item
              where i.code == code
              select i {
                id
                label
              }
            }

            mutation create_item(id: Uuid, tenant_id: Uuid, code: Code, label: Label) {
              insert Item i {
                i.id = id
                i.tenant_id = tenant_id
                i.code = code
                i.label = label
              }
            }
            """;

        var oldResult = Run(withSemicolons);
        var newResult = Run(withoutSemicolons);

        await Assert.That(oldResult.Diagnostics).IsEmpty();
        await Assert.That(newResult.Diagnostics).IsEmpty();

        var oldTrees = oldResult
            .GeneratedTrees.OrderBy(x => x.FilePath, StringComparer.Ordinal)
            .Select(x => (x.FilePath, Text: WithoutEmbeddedSources(x.FilePath, x.ToString())))
            .ToList();

        var newTrees = newResult
            .GeneratedTrees.OrderBy(x => x.FilePath, StringComparer.Ordinal)
            .Select(x => (x.FilePath, Text: WithoutEmbeddedSources(x.FilePath, x.ToString())))
            .ToList();

        await Assert.That(newTrees).IsEquivalentTo(oldTrees);
    }

    // '__GoodbSchemaSnapshot.g.cs' embeds the raw '.goql' text in 'Sources = ...'; everything else (types, bindings,
    // SQL, and lowered table/column/constraint snapshots) must be byte-for-byte identical.
    private static string WithoutEmbeddedSources(string filePath, string text)
    {
        if (!filePath.EndsWith("__GoodbSchemaSnapshot.g.cs", StringComparison.Ordinal))
        {
            return text;
        }

        var marker = text.IndexOf("Sources =", StringComparison.Ordinal);

        return marker < 0 ? text : text[..marker];
    }

    [Test]
    public async Task Semicolon_separates_two_items_on_one_line_and_is_accepted_at_end_of_line()
    {
        const string text = """
            module app; scalar Code extending String @max_length(10)
            entity Badge { id: Long @primary; label: String; }
            entity Tag { id: Long @primary; name: String }
            """;

        var result = Run(text);

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task CrLf_and_end_of_file_without_trailing_newline_end_items_like_Lf()
    {
        var crlf =
            "module app\r\nscalar Code extending String\r\nentity E {\r\n  id: Int @primary\r\n  name: String\r\n}";

        var result = Run(crlf);

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task End_of_file_after_bodyless_declaration_without_newline_needs_no_semicolon()
    {
        var result = Run("module app\nscalar Code extending String");

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("module app entity E { id: Int @primary }", "put ';' between 'app' and 'entity'")]
    [Arguments(
        "module app\nscalar A extending Int scalar B extending String",
        "put ';' between 'Int' and 'scalar'"
    )]
    [Arguments(
        "module app\nentity E { id: Int @primary name: String }",
        "put ';' between '@primary' and 'name'"
    )]
    [Arguments(
        "module app\nentity E { id: Int @primary; a: Int; b: Int; rules { unique(a, b) check(a < b) } }",
        "put ';' between ')' and 'check'"
    )]
    public async Task Two_items_on_one_line_without_semicolon_report_ORM655(
        string text,
        string expectedMessage
    )
    {
        var diagnostics = Run(text).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM655"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains(expectedMessage);
    }

    [Test]
    public async Task ORM655_points_between_the_two_items_on_the_line()
    {
        const string text = "module app\nentity E { id: Int @primary name: String }";
        var diagnostic = Run(text).Diagnostics.Single();
        var span = diagnostic.Location.GetLineSpan();

        await Assert.That(diagnostic.Id).IsEqualTo("ORM655");
        await Assert.That(span.StartLinePosition.Line).IsEqualTo(1);
        await Assert.That(span.StartLinePosition.Character).IsEqualTo(27);
        await Assert.That(span.EndLinePosition.Character).IsEqualTo(28);
    }

    [Test]
    [Arguments("module app\nentity E { id: Int @primary, name: String }")]
    [Arguments("module app\nrecord R { a: Int, b: String }")]
    [Arguments(
        "module app\nentity E { id: Int @primary\n  a: Int\n  b: Int\n  rules {\n    unique(a, b),\n    check(a < b)\n  }\n}"
    )]
    public async Task Comma_between_items_in_block_reports_ORM656(string text)
    {
        var diagnostics = Run(text).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM656"]);
    }

    [Test]
    public async Task Delimiters_suppress_line_breaks_inside_parentheses_and_brackets()
    {
        const string text = """
            module app

            function join_pair(
              a: String,
              b: String
            ): String = "concat"

            entity Item {
              id: Int @primary
              tag: String @one_of(
                "open",
                "closed"
              )
              a: Int
              b: Int

              rules {
                unique(
                  a,
                  b
                )
              }
            }

            query filtered(
              tags: List<String>
            ) {
              from i in Item
              where i.tag in [
                "open",
                "closed"
              ]
              select i
            }
            """;

        var result = Run(text);

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Member_annotations_and_unfinished_lines_continue_across_new_lines()
    {
        const string text = """
            module app

            entity Owner {
              id: Int @primary
            }

            entity Item {
              id:
                Int
                @primary
              owner: Owner
                @when_deleted(delete)
              code: String
                @unique
                @max_length(20)
            }

            scalar Code extending
              String @max_length(10)

            alias ItemCode =
              Code
            """;

        var result = Run(text);

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Comments_end_with_their_line_and_multiline_block_comments_end_items()
    {
        const string text = """
            module app // module comment

            entity Item {
              id: Int @primary # primary key
              a: Int /* single-line comment */ @unique
              b: Int /* spans
              two lines */ c: Int
            }
            """;

        var result = Run(text);

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Single_line_block_comment_does_not_separate_two_items_on_one_line()
    {
        const string text = "module app\nentity E { id: Int @primary /* comment */ name: String }";
        var diagnostics = Run(text).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM655"]);
    }

    [Test]
    public async Task Keyword_named_members_and_fields_work_across_new_lines()
    {
        const string text = """
            module app

            entity Entry {
              id: Int @primary
              by: String
              in: String
              is: String
              like: String
              and: String
              or: String
              into: String
              rules: String
            }

            query read_entries() {
              from e in Entry
              select e {
                id
                by
                in
                is
                like
                and
                or
                into
                rules
              }
            }

            mutation write_entry(
              id: Int,
              v: String
            ) {
              insert Entry e {
                e.id = id
                e.by = v
                e.in = v
                e.is = v
                e.like = v
                e.and = v
                e.or = v
                e.into = v
                e.rules = v
              }
            }
            """;

        var result = Run(text);

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Top_level_body_declarations_need_nothing_after_their_closing_brace()
    {
        const string text =
            "module app\nentity A { id: Int @primary } entity B { id: Int @primary } record R { x: Int } query q() { from a in A select a } mutation m(id: Int) { insert A a { a.id = id } }";
        var result = Run(text);

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("query q() { let a = 1 select a }", "put ';' between '1' and 'select'")]
    [Arguments(
        "query q() { from e in Item let a = 1 let b = 2; select e }",
        "put ';' between '1' and 'let'"
    )]
    [Arguments(
        "query q() { from e in Item let a = 1 where e.id == a select e }",
        "put ';' between '1' and 'where'"
    )]
    [Arguments(
        "query q() { from e in Item let a = 1 order by e.id select e }",
        "put ';' between '1' and 'order'"
    )]
    [Arguments(
        "query q() { from e in Item let a = 1 skip 1 select e }",
        "put ';' between '1' and 'skip'"
    )]
    [Arguments(
        "query q() { from e in Item let a = 1 take 5 select e }",
        "put ';' between '1' and 'take'"
    )]
    [Arguments(
        "query q() { from e in Item let a = 1 join o in Item on o.id == e.id select e }",
        "put ';' between '1' and 'join'"
    )]
    [Arguments(
        "query q() { from e in Item let a = 1 for update select e }",
        "put ';' between '1' and 'for'"
    )]
    public async Task Let_followed_by_a_clause_on_the_same_line_without_semicolon_reports_ORM655(
        string unit,
        string expectedMessage
    )
    {
        var text = $"module app\nentity Item {{ id: Int @primary }}\n{unit}";
        var diagnostics = Run(text).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM655"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains(expectedMessage);
    }

    [Test]
    public async Task Let_followed_by_semicolon_or_new_line_and_same_line_clauses_without_let_are_valid()
    {
        const string text = """
            module app

            entity Item {
              id: Int @primary
              name: String
            }

            query one() { from e in Item let a = 1; where e.id == a select e }
            query two() { let a = 1; select a }
            query three() { from e in Item where e.id > 0 order by e.id skip 1 take 5 select e }
            query four() {
              from e in Item
              let a = 1
              let b = a + 1
              where e.id == b
              select e
            }
            """;

        var result = Run(text);

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments(
        "mutation m() { insert A a { a.id = 1 } insert B b { b.id = 2 } }",
        "put ';' between '}' and 'insert'"
    )]
    [Arguments(
        "mutation m() { insert A a { a.id = 1 } update A a where a.id == 1 set { a.name = \"x\" } }",
        "put ';' between '}' and 'update'"
    )]
    [Arguments(
        "mutation m() { delete A a where a.id == 1 delete B b where b.id == 2 }",
        "put ';' between '1' and 'delete'"
    )]
    [Arguments(
        "mutation m() { atomic { insert A a { a.id = 1 } } atomic { insert B b { b.id = 2 } } }",
        "put ';' between '}' and 'atomic'"
    )]
    [Arguments(
        "mutation m() { with x = (insert A a { a.id = 1 }) insert B b { b.id = x } }",
        "put ';' between ')' and 'insert'"
    )]
    [Arguments(
        "mutation m() { insert A a { a.id = 1 a.name = \"x\" } }",
        "put ';' between '1' and 'a'"
    )]
    [Arguments(
        "mutation m() { update A a where a.id == 1 set { a.name = \"x\" a.note = \"y\" } }",
        "put ';' between '\"x\"' and 'a'"
    )]
    [Arguments("query q() { from a in A select a { id name } }", "put ';' between 'id' and 'name'")]
    [Arguments(
        "query q() { from a in A select { id = a.id name = a.name } }",
        "put ';' between 'id' and 'name'"
    )]
    [Arguments(
        "mutation m() { insert A a { a.id = 1; a.name = \"x\"; a.note = \"y\" } returning { a.id a.name } }",
        "put ';' between 'id' and 'a'"
    )]
    public async Task Two_unit_items_on_one_line_without_semicolon_report_ORM655(
        string unit,
        string expectedMessage
    )
    {
        const string schema = """
            module app
            entity A { id: Int @primary; name: String; note: String }
            entity B { id: Int @primary }
            """;

        var diagnostics = Run($"{schema}\n{unit}").Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM655"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains(expectedMessage);
    }

    [Test]
    public async Task Semicolon_separates_mutation_commands_and_block_items_on_one_line()
    {
        const string text = """
            module app
            entity A { id: Int @primary; name: String; note: String }
            entity B { id: Int @primary }

            mutation m() {
              atomic {
                insert A a { a.id = 1; a.name = "x"; a.note = "y" }; insert B b { b.id = 2 }
                delete A a where a.id == 1; delete B b where b.id == 2
              }
            }

            query q() {
              from a in A
              select a { id; label = a.name }
            }
            """;

        var result = Run(text);

        await Assert.That(result.Diagnostics).IsEmpty();

        const string twoAtomics = """
            module app
            entity A { id: Int @primary; name: String; note: String }
            entity B { id: Int @primary }

            mutation two_atomics() {
              atomic { insert A a { a.id = 3; a.name = "a"; a.note = "b" } }; atomic { insert B b { b.id = 4 } }
            }
            """;

        var atomicErrors = Run(twoAtomics)
            .Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)
            .ToList();

        await Assert.That(atomicErrors).IsEmpty();
    }

    [Test]
    [Arguments("query q() { from a in A select a { id, name } }")]
    [Arguments("query q() { from a in A select { id = a.id, name = a.name } }")]
    [Arguments("mutation m() { insert A a { a.id = 1, a.name = \"x\"; a.note = \"y\" } }")]
    [Arguments(
        "mutation m() { update A a where a.id == 1 set { a.name = \"x\", a.note = \"y\" } }"
    )]
    [Arguments(
        "mutation m() { insert A a { a.id = 1; a.name = \"x\"; a.note = \"y\" } returning { a.id, a.name } }"
    )]
    [Arguments(
        "mutation m() { insert A a matched by a.id { a.id = 1; a.name = \"x\"; a.note = \"y\" } else update { a.name = \"z\", a.note = \"w\" } }"
    )]
    [Arguments(
        "mutation m() { update A a matched by a.id == 1 { a.name = \"x\", a.note = \"y\" } else insert { a.name = \"z\"; a.note = \"w\" } }"
    )]
    public async Task Comma_between_unit_block_items_reports_ORM656(string unit)
    {
        const string schema = """
            module app
            entity A { id: Int @primary; name: String; note: String }
            """;

        var diagnostics = Run($"{schema}\n{unit}").Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM656"]);
    }

    [Test]
    public async Task Commas_remain_valid_in_lists_and_clause_lists_without_delimiters()
    {
        const string text = """
            module app

            function norm(a: String, b: String): String = postgres::"concat", sqlite::"concat"

            trait T1 { a: String }
            trait T2 { b: String }

            entity Item extending T1, T2 {
              id: Int @primary
              tag: String @one_of("x", "y")
            }

            query ordered() {
              from i in Item
              where i.tag in ["x", "y"]
              order by i.a ascending, i.b descending
              select i
            }

            mutation upsert_item(id: Int, a: String, b: String, tag: String) {
              insert Item i matched by i.id {
                i.id = id
                i.a = a
                i.b = b
                i.tag = tag
              }
              else update same except i.a, i.b
            }
            """;

        var result = Run(text);

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("module app\n@schema(\"s\")\nentity E { id: Int @primary }")]
    [Arguments(
        "module app\nscalar Code extending String\n@max_length(10)\nentity E { id: Int @primary }"
    )]
    [Arguments(
        "module app\nsession tenant: Uuid\n@postgres::setting(\"app.tenant\")\nentity E { id: Int @primary }"
    )]
    [Arguments(
        "module app\npostgres::extension pg_trgm\n@schema(\"ext\")\nentity E { id: Int @primary }"
    )]
    public async Task Rule7_top_level_annotation_on_next_line_belongs_to_declaration_below(
        string text
    )
    {
        var diagnostics = Run(text).Diagnostics;

        await Assert.That(diagnostics).IsNotEmpty();
    }

    [Test]
    public async Task Rule7_allows_wrapping_arguments_inside_annotation_parentheses()
    {
        const string text = """
            module app @schema(
              "custom"
            )

            scalar Code extending String @max_length(
              20
            )

            entity E { id: Int @primary }
            """;

        var result = Run(text);

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Multiline_json_cast_and_aggregate_query_inside_parentheses_follow_line_ends()
    {
        const string text = """
            module app

            entity Event {
              id: Int @primary
              payload: Json
              orders: Set<Order>
            }

            entity Order {
              id: Int @primary
              event: Event
              total: Double
            }

            query summary() {
              from e in Event
              select {
                city = e.payload["city"]
                  as String
                high = count(
                  from o in e.orders
                  let threshold = 10.0
                  where o.total > threshold
                )
              }
            }
            """;

        var result = Run(text);

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Reference_by_clause_continues_across_lines_while_member_named_by_starts_a_new_item()
    {
        const string text = """
            module school

            entity Room {
              tenant_id: Uuid
              code: String

              rules {
                primary(tenant_id, code)
              }
            }

            entity Booking {
              id: Uuid @primary
              tenant_id: Uuid
              room: Room
                by (
                  tenant_id shared,
                  code
                )
                @when_deleted(restrict)
              by: String
            }
            """;

        var result = Run(text);

        await Assert.That(result.Diagnostics).IsEmpty();

        const string sameLine = """
            module school
            entity Room { id: Int @primary }
            entity Booking { id: Int @primary; room: Room by: String }
            """;

        var diagnostics = Run(sameLine).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM655"]);
    }

    [Test]
    public async Task Next_line_members_named_db_primary_or_concurrency_are_not_read_as_removed_modifiers()
    {
        const string text = """
            module app

            entity Purchase {
              id: Int @primary
              note: String @column("note_col")
              db: String
              primary: Int
              concurrency: Int
            }
            """;

        var result = Run(text);

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Stray_semicolon_on_its_own_line_is_not_consumed_by_previous_declaration()
    {
        const string text = """
            module app
            ;
            entity E { id: Int @primary }
            """;

        var diagnostics = Run(text).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM001"]);
    }

    [Test]
    public async Task Missing_closing_brace_and_broken_member_recover_to_next_declaration()
    {
        const string text = """
            module app

            entity First {
              id: Int @primary
              broken:
              name: String

            @table("tb_second")
            entity Second {
              id: Int @primary
              bad: int
            }
            """;

        var ids = Run(text).Diagnostics.Select(x => x.Id).ToList();

        await Assert.That(ids).Contains("ORM001");
        await Assert.That(ids).Contains("ORM003");
    }

    [Test]
    [Arguments("is")]
    [Arguments("like")]
    [Arguments("not")]
    [Arguments("as")]
    public async Task Contextual_operator_alias_on_next_line_starts_next_assignment(string alias)
    {
        var text = $$"""
            module app

            entity Order {
              id: Int @primary
              total: Int
            }

            mutation add(id: Int, total: Int) {
              insert Order {{alias}} {
                {{alias}}.id = id
                {{alias}}.total = total
              }
            }
            """;

        var result = Run(text);

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Bare_not_in_and_as_fields_on_consecutive_lines_do_not_continue_previous_expression()
    {
        const string text = """
            module app

            entity Event {
              id: Int @primary
              title: String
              not: String
              in: String
              or: String
              and: String
              as: String
              name: String
              payload: Json
            }

            query read_fields() {
              from e in Event
              select e {
                label = e.title
                not
                in
                or
                and
              }
            }

            query read_as_and_name() {
              from e in Event
              select e {
                raw = e.payload["a"] as String
                as
                name
              }
            }

            query read_multiline_cast() {
              from e in Event
              select e {
                val = e.payload["a"]
                  as String
                name
              }
            }
            """;

        var result = Run(text);

        await Assert.That(result.Diagnostics).IsEmpty();

        const string bareAsAfterIndex = """
            module app

            entity Event {
              id: Int @primary
              as: String
              name: String
              payload: Json
            }

            query read_bare_as() {
              from e in Event
              select e {
                raw = e.payload["a"]
                as
                name
              }
            }
            """;

        var ids = Run(bareAsAfterIndex).Diagnostics.Select(x => x.Id).ToList();

        // 'e.payload["a"]' without 'as Type' is ORM670, not a JSON cast 'as name' (ORM671) or syntax error.
        await Assert.That(ids).IsEquivalentTo(["ORM670"]);
    }

    private static GeneratorDriverRunResult Run(string text) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", text))
            .RunGenerators(CSharpCompilation.Create("LineEndTests"))
            .GetRunResult();
}
