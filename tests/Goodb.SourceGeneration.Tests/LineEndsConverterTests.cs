using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 090: <c>tooling/convert-annotations</c> rewrites GoodbQL and GOML to line-ended items.</summary>
public sealed class LineEndsConverterTests
{
    [Test]
    public async Task Removes_trailing_semicolons_and_keeps_same_line_separators()
    {
        const string before = """
            module shop;

            session tenant_id: Uuid;
            scalar Code extending String @max_length(20);
            alias Label = String;

            entity Badge { id: Long @primary; owner: String; }

            entity Item {
              id: Uuid @primary;
              code: Code;

              rules {
                unique(id, code);
              }
            }
            """;

        const string expected = """
            module shop

            session tenant_id: Uuid
            scalar Code extending String @max_length(20)
            alias Label = String

            entity Badge { id: Long @primary; owner: String }

            entity Item {
              id: Uuid @primary
              code: Code

              rules {
                unique(id, code)
              }
            }
            """;

        await AssertConvertsAndIsIdempotent("schema.goql", before, expected);
    }

    [Test]
    public async Task Replaces_commas_in_blocks_and_preserves_commas_in_lists()
    {
        const string before = """
            module app;

            function norm(a: String, b: String): String = postgres::"concat", sqlite::"concat";

            entity Item extending BaseA, BaseB {
              id: Int @primary;
              a: String;
              b: String;
              tag: String @one_of("x", "y");
            }

            query q() {
              from i in Item
              where i.tag in ["x", "y"]
              order by i.a ascending, i.b descending
              select i { id, label = i.a }
            }

            mutation m(id: Int, a: String, b: String, tag: String) {
              insert Item i matched by i.id {
                i.id = id,
                i.a = a,
                i.b = b,
                i.tag = tag,
              }
              else update same except i.a, i.b {
                i.tag = tag, i.a = a
              }
              returning { i.id, i.a }
            }
            """;

        const string expected = """
            module app

            function norm(a: String, b: String): String = postgres::"concat", sqlite::"concat"

            entity Item extending BaseA, BaseB {
              id: Int @primary
              a: String
              b: String
              tag: String @one_of("x", "y")
            }

            query q() {
              from i in Item
              where i.tag in ["x", "y"]
              order by i.a ascending, i.b descending
              select i { id; label = i.a }
            }

            mutation m(id: Int, a: String, b: String, tag: String) {
              insert Item i matched by i.id {
                i.id = id
                i.a = a
                i.b = b
                i.tag = tag
              }
              else update same except i.a, i.b {
                i.tag = tag; i.a = a
              }
              returning { i.id; i.a }
            }
            """;

        await AssertConvertsAndIsIdempotent("units.goql", before, expected);
    }

    [Test]
    public async Task Inserts_missing_semicolons_between_same_line_items_lets_and_commands()
    {
        const string before = """
            module app;

            query q() { from u in User let a = 1 where u.id == a select u { id name } }

            mutation m() {
              insert A a { a.id = 1 a.name = "x" } insert B b { b.id = 2 }
            }
            """;

        const string expected = """
            module app

            query q() { from u in User let a = 1; where u.id == a select u { id; name } }

            mutation m() {
              insert A a { a.id = 1; a.name = "x" }; insert B b { b.id = 2 }
            }
            """;

        await AssertConvertsAndIsIdempotent("same_line.goql", before, expected);
    }

    [Test]
    public async Task Moves_rule7_annotations_onto_their_declaration_line()
    {
        const string before = """
            module app
              @schema("custom");

            scalar Code extending String
              @max_length(20);

            session tenant: Uuid
              @postgres::setting("app.tenant");

            function f(
              a: String
                @postgres::column_type("daterange")
            ): String
              @postgres::column_type("daterange")
              = "f";

            postgres::extension pg_trgm
              @schema("ext");

            @table("tb_item")
            entity Item {
              id: Int @primary;
            }
            """;

        const string expected = """
            module app @schema("custom")

            scalar Code extending String @max_length(20)

            session tenant: Uuid @postgres::setting("app.tenant")

            function f(
              a: String
                @postgres::column_type("daterange")
            ): String @postgres::column_type("daterange")
              = "f"

            postgres::extension pg_trgm @schema("ext")

            @table("tb_item")
            entity Item {
              id: Int @primary
            }
            """;

        await AssertConvertsAndIsIdempotent("rule7.goql", before, expected);
    }

    [Test]
    public async Task Preserves_comments_and_sql_blocks_in_migrations_and_inserts_block_semicolons()
    {
        const string before = """
            module app; # app module

            # table comment
            create entity A {
              id: Int @primary; // key
              name: String; /* inline */
            } create entity B { id: Int @primary; }

            alter entity A {
              add note: String?;
              drop name;
            }

            sql {
              CREATE INDEX idx_a ON a(id);
              INSERT INTO a (id, note) VALUES (1, 'keep, ; here');
            } postgres::sql {
              ANALYZE a;
            }

            insert A a { a.id = 1, a.note = "ok" };
            """;

        const string expected = """
            module app # app module

            # table comment
            create entity A {
              id: Int @primary // key
              name: String /* inline */
            }; create entity B { id: Int @primary }

            alter entity A {
              add note: String?
              drop name
            }

            sql {
              CREATE INDEX idx_a ON a(id);
              INSERT INTO a (id, note) VALUES (1, 'keep, ; here');
            }; postgres::sql {
              ANALYZE a;
            }

            insert A a { a.id = 1; a.note = "ok" }
            """;

        await AssertConvertsAndIsIdempotent("0001_init.goml", before, expected);
    }

    [Test]
    public async Task Keeps_semicolon_when_single_line_block_comment_sits_between_two_items()
    {
        const string before = "entity E { id: Int @primary; /* same line */ name: String; }";
        const string expected = "entity E { id: Int @primary; /* same line */ name: String }";

        await AssertConvertsAndIsIdempotent("comments.goql", before, expected);
    }

    [Test]
    public async Task Removes_semicolon_before_multiline_block_comment()
    {
        const string before = "entity E { id: Int @primary; /* breaks\n  line */ name: String; }";
        const string expected = "entity E { id: Int @primary /* breaks\n  line */ name: String }";

        await AssertConvertsAndIsIdempotent("multiline_comment.goql", before, expected);
    }

    [Test]
    public async Task Preserves_CrLf_and_file_without_trailing_newline()
    {
        const string before = "module app;\r\nentity E {\r\n  id: Int @primary;\r\n}";
        const string expected = "module app\r\nentity E {\r\n  id: Int @primary\r\n}";

        await AssertConvertsAndIsIdempotent("crlf.goql", before, expected);
    }

    [Test]
    public async Task Converts_GoodbQL_in_CSharp_strings_and_leaves_SQL_and_JSON_strings_untouched()
    {
        const string before = """"
            public sealed class Sample
            {
                private const string Schema =
                    """
                    module app;
                    entity User {
                      id: Int @primary;
                      name: String;
                    }
                    query q() { from u in User select u { id, name } }
                    """;

                private const string Inline = "insert User u { u.id = 1, u.name = \"a\" };";
                private const string SqlSelect = "SELECT id, name FROM users WHERE id = 1;";
                private const string SqlDelete = "delete from users where id = 1;";
                private const string SqlUpdate = "update users set name = 'a' where id = 1;";
                private const string SqlInsert = "insert into users (id, name) values (1, 'a');";
                private const string Json = "{ \"a\": 1, \"b\": 2 }";
                private const string Conn = "Host=localhost;Port=5432;Database=app;";
            }
            """";

        const string expected = """"
            public sealed class Sample
            {
                private const string Schema =
                    """
                    module app
                    entity User {
                      id: Int @primary
                      name: String
                    }
                    query q() { from u in User select u { id; name } }
                    """;

                private const string Inline = "insert User u { u.id = 1; u.name = \"a\" }";
                private const string SqlSelect = "SELECT id, name FROM users WHERE id = 1;";
                private const string SqlDelete = "delete from users where id = 1;";
                private const string SqlUpdate = "update users set name = 'a' where id = 1;";
                private const string SqlInsert = "insert into users (id, name) values (1, 'a');";
                private const string Json = "{ \"a\": 1, \"b\": 2 }";
                private const string Conn = "Host=localhost;Port=5432;Database=app;";
            }
            """";

        await AssertConvertsAndIsIdempotent("Sample.cs", before, expected);
    }

    [Test]
    public async Task Converts_Markdown_code_blocks_and_tables_while_leaving_sql_and_prose_alone()
    {
        const string before = """
            Prose keeps `entity E { id: Int; }` untouched.

            | Form | Example |
            | --- | --- |
            | Shape | `query q() { from u in User select u { id, name } }` |

            ```sql
            SELECT id, name FROM users;
            ```

            ```goodbql
            module app;

            entity User {
              id: Int @primary;
              name: String;
            }
            ```

            ```goml
            create entity User {
              id: Int @primary;
            }

            sql {
              SELECT 1;
            }
            ```
            """;

        const string expected = """
            Prose keeps `entity E { id: Int; }` untouched.

            | Form | Example |
            | --- | --- |
            | Shape | `query q() { from u in User select u { id; name } }` |

            ```sql
            SELECT id, name FROM users;
            ```

            ```goodbql
            module app

            entity User {
              id: Int @primary
              name: String
            }
            ```

            ```goml
            create entity User {
              id: Int @primary
            }

            sql {
              SELECT 1;
            }
            ```
            """;

        await AssertConvertsAndIsIdempotent("Guide.md", before, expected);
    }

    [Test]
    public async Task Inserts_semicolon_after_null_coalescing_on_same_line_in_assignments_and_shapes()
    {
        const string before = """
            module app;

            query q(fallback: String) {
              from u in Upload
              select { u.id, digest = u.previous ?? fallback size = u.digest.Length }
            }

            mutation fill(id: Int, a: String?, b: String?) {
              update Sheet s where s.id == id
              set { s.email = a ?? s.email s.handle = b ?? s.handle }
            }
            """;

        const string expected = """
            module app

            query q(fallback: String) {
              from u in Upload
              select { u.id; digest = u.previous ?? fallback; size = u.digest.Length }
            }

            mutation fill(id: Int, a: String?, b: String?) {
              update Sheet s where s.id == id
              set { s.email = a ?? s.email; s.handle = b ?? s.handle }
            }
            """;

        await AssertConvertsAndIsIdempotent("coalesce.goql", before, expected);
    }

    [Test]
    public async Task Preserves_commas_in_reference_by_clause_and_rewrites_member_named_by()
    {
        const string before = """
            module school;

            entity Room {
              tenant_id: Uuid;
              code: String;

              rules {
                primary(tenant_id, code);
              }
            }

            entity Booking {
              id: Uuid @primary;
              tenant_id: Uuid;
              room: Room
                by (tenant_id shared, code)
                @when_deleted(restrict);
              by: String;
            }
            """;

        const string expected = """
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
                by (tenant_id shared, code)
                @when_deleted(restrict)
              by: String
            }
            """;

        await AssertConvertsAndIsIdempotent("relations.goql", before, expected);
    }

    [Test]
    public async Task Converts_aggregate_queries_and_multiline_json_casts()
    {
        const string before = """
            module app;

            query summary() {
              from e in Event
              select {
                city = e.payload["city"]
                  as String,
                paid = count(from o in e.orders let x = o.total where x > 0)
              }
            }
            """;

        const string expected = """
            module app

            query summary() {
              from e in Event
              select {
                city = e.payload["city"]
                  as String
                paid = count(from o in e.orders let x = o.total; where x > 0)
              }
            }
            """;

        await AssertConvertsAndIsIdempotent("agg_json.goql", before, expected);
    }

    [Test]
    public async Task Leaves_CSharp_interpolations_concatenated_fragments_cursors_and_prose_intact()
    {
        const string before = """"
            public sealed class Edge
            {
                private const string Prefix = "module app; " + "entity E { id: Int @primary; }";
                private const string Cursor = "entity Product {\n  id: Int @primary;\n  code: String;\n  @|\n}";
                private const string GenericCursor = "entity A { id: Int @primary; m: Map<|, Item>; }";
                private const string IncompleteCommand = "insert Page p matched |";
                private const string InvalidCommand = "delete Product p where p.id == id returning p.tags";
                private const string Prose = "let next = b.owner.name\n\nvalue of a let\n\nType: String";

                public static string WithBody(string body) => "module app; " + body;

                public static string WithAnn(string ann) => $"scalar S extending Int {ann};";

                public static string WithMatch(string matchedBy, string block) =>
                    $"insert Item i matched by {matchedBy} {block}";
            }
            """";

        const string expected = """"
            public sealed class Edge
            {
                private const string Prefix = "module app; " + "entity E { id: Int @primary }";
                private const string Cursor = "entity Product {\n  id: Int @primary\n  code: String\n  @|\n}";
                private const string GenericCursor = "entity A { id: Int @primary; m: Map<|, Item> }";
                private const string IncompleteCommand = "insert Page p matched |";
                private const string InvalidCommand = "delete Product p where p.id == id returning p.tags";
                private const string Prose = "let next = b.owner.name\n\nvalue of a let\n\nType: String";

                public static string WithBody(string body) => "module app; " + body;

                public static string WithAnn(string ann) => $"scalar S extending Int {ann};";

                public static string WithMatch(string matchedBy, string block) =>
                    $"insert Item i matched by {matchedBy} {block}";
            }
            """";

        await AssertConvertsAndIsIdempotent("Edge.cs", before, expected);
    }

    private static async Task AssertConvertsAndIsIdempotent(
        string name,
        string before,
        string expected
    )
    {
        var (exitCode, converted, output) = Run(name, before);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);

        var (secondExit, secondConverted, _) = Run(name, converted);

        await Assert.That(secondExit).IsEqualTo(0);
        await Assert.That(secondConverted).IsEqualTo(expected);
        _ = output;
    }

    private static (int ExitCode, string Converted, string Output) Run(string name, string text)
    {
        var directory = Directory.CreateTempSubdirectory("goodb-convert-090-");

        try
        {
            var file = Path.Combine(directory.FullName, name);
            File.WriteAllText(file, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var start = new ProcessStartInfo("dotnet", [ConverterTool.Executable, file])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();

            if (process.ExitCode is not (0 or 1))
            {
                throw new InvalidOperationException(output + error.GetAwaiter().GetResult());
            }

            return (process.ExitCode, File.ReadAllText(file), output);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
