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
            "module app\nentity A { id: Int @primary } entity B { id: Int @primary }";
        var result = Run(text);

        await Assert.That(result.Diagnostics).IsEmpty();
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

    private static GeneratorDriverRunResult Run(string text) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", text))
            .RunGenerators(CSharpCompilation.Create("LineEndTests"))
            .GetRunResult();
}
