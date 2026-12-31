using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 090: <c>tooling/convert-annotations</c> rewrites GoodbQL and GOML to line-ended items.</summary>
public sealed class LineEndsConverterTests
{
    // The compiler does not read the new ones yet, so the repository still has them.
    private static readonly Regex FormsOf105 = new(
        @"session::|std::|\.(ToUpper|ToLower|Trim|StartsWith|EndsWith|Contains|ContainsKey|Length)\b"
    );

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

            query q() { from u in User let a = 1 let b = 2; where u.id == a select u { id name } }

            mutation m() {
              insert A a { a.id = 1 a.name = "x" } insert B b { b.id = 2 }
            }
            """;

        const string expected = """
            module app

            query q() { from u in User let a = 1; let b = 2; where u.id == a select u { id; name } }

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
              select { u.id; digest = u.previous ?? fallback; size = length(u.digest) }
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
    public async Task Leaves_the_time_zone_of_an_instant_with_it()
    {
        const string text = """
            module app

            query days(tz: String, ids: List<Int>) {
              from s in Sale
              where s.sold_at in zone tz > s.at
              select { s.id; at = s.sold_at in zone tz; own = s.sold_at in zone s.tz; day = (s.sold_at in zone "UTC").date }
            }

            query found(zone: List<Int>) {
              from s in Sale
              where s.id in zone
              order by s.id
              select {
                is_there = s.id in zone
                s.id
              }
            }

            """;

        await AssertLeftAsItIs("zones.goql", text);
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
                paid = count(from o in e.orders let x = o.total where x > 0)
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

    [Test]
    public async Task Leaves_annotations_of_line_ended_members_where_they_are()
    {
        const string schema = """
            module app

            session tenant_id: Uuid

            entity E {
              id: Int @primary
              tenant: Uuid @postgres::column_type("varchar(36)") @default(session.tenant_id)
              note: String
              code: String @sqlite::check(code != "") @max_length(20)
              state: String @postgres::column_type("text") @one_of("a", "b")
              key: Int @postgres::column_type("int4") @primary
              last: String
            }
            """;

        await AssertLeftAsItIs("members.goql", schema);
    }

    [Test]
    public async Task Leaves_annotations_on_lines_of_their_own_with_the_member_above()
    {
        const string schema = """
            module app

            entity E {
              id: Int
                @primary
              tenant: Uuid
                @postgres::column_type("varchar(36)")
                @default(session.tenant_id)
              note: String
                @sqlite::check(note != "")
                @max_length(20)
              last: String
            }
            """;

        await AssertLeftAsItIs("own_lines.goql", schema);
    }

    [Test]
    public async Task Leaves_the_annotations_of_a_scalar_and_of_a_module()
    {
        const string schema = """
            module app @postgres::schema("a") @schema("b")

            scalar Code extending String @postgres::column_type("text") @max_length(20)
            scalar Name extending String @max_length(20)

            session tenant: Uuid @postgres::setting("app.tenant") @sqlite::setting("tenant")

            entity E {
              id: Int @primary
            }
            """;

        await AssertLeftAsItIs("scalars.goql", schema);
    }

    [Test]
    public async Task Leaves_line_ended_members_of_migrations()
    {
        const string schema = """
            module app

            create entity E {
              id: Int @primary
              tenant: Uuid @postgres::column_type("varchar(36)") @default("x")
              note: String
            }

            alter entity E {
              add code: String @sqlite::check(code != "") @max_length(20) = "a"
              add label: String? @postgres::column_type("text") @max_length(5)
              add last: String?
            }
            """;

        await AssertLeftAsItIs("0001_init.goml", schema);
    }

    [Test]
    public async Task Leaves_members_named_as_the_removed_modifiers()
    {
        const string schema = """
            module app

            entity E {
              id: Int @primary
              check: Bool
              primary: Int
              flag: Bool
              concurrency: Int
              other: String
              db: String
            }
            """;

        await AssertLeftAsItIs("modifiers.goql", schema);
    }

    [Test]
    public async Task Converts_an_old_reference_after_a_member_that_a_new_line_ends()
    {
        const string before = """
            module app

            entity Room {
              tenant_id: Uuid
              code: String

              rules {
                primary(tenant_id, code)
              }
            }

            entity Booking {
              id: Uuid @primary
              tenant_id: Uuid @postgres::column_type("uuid")
              note: String
              room: Room(tenant_id: tenant_id)
              other: Int
            }
            """;

        const string expected = """
            module app

            entity Room {
              tenant_id: Uuid
              code: String

              rules {
                primary(tenant_id, code)
              }
            }

            entity Booking {
              id: Uuid @primary
              tenant_id: Uuid @postgres::column_type("uuid")
              note: String
              room: Room by (tenant_id shared, code)
              other: Int
            }
            """;

        await AssertConvertsAndIsIdempotent("reference.goql", before, expected);
    }

    [Test]
    public async Task Takes_the_key_of_a_reference_from_the_members_of_a_line_ended_entity()
    {
        const string before = """
            module app

            entity Room {
              tenant_id: Uuid
              code: String @primary
              number: Int @primary
            }

            entity Booking {
              id: Uuid @primary
              room: Room(number: id)
            }
            """;

        const string expected = """
            module app

            entity Room {
              tenant_id: Uuid
              code: String @primary
              number: Int @primary
            }

            entity Booking {
              id: Uuid @primary
              room: Room by (code, number shared with id)
            }
            """;

        await AssertConvertsAndIsIdempotent("key.goql", before, expected);
    }

    [Test]
    public async Task Moves_the_rule_of_a_member_of_a_line_ended_entity_under_its_own_name()
    {
        const string before = """
            module app

            entity E {
              id: Int @primary
              deleted: Bool
              code: String @unique(where: deleted == false)
            }
            """;

        const string expected = """
            module app

            entity E {
              id: Int @primary
              deleted: Bool
              code: String

              rules {
                unique(code, where: deleted == false)
              }
            }
            """;

        await AssertConvertsAndIsIdempotent("rules.goql", before, expected);
    }

    [Test]
    public async Task Converts_a_member_block_after_a_member_that_a_new_line_ends()
    {
        const string before = """
            entity E {
              id: Int @primary
              name: String { constraint max_length(3); };
            }
            """;

        const string expected = """
            entity E {
              id: Int @primary
              name: String @max_length(3)
            }
            """;

        await AssertConvertsAndIsIdempotent("block.goql", before, expected);
    }

    [Test]
    public async Task Takes_the_at_off_a_rule_of_alter_entity_that_a_new_line_ends()
    {
        const string before = """
            alter entity E {
              add @unique(a, b)
              add @primary(a)
            }
            """;

        const string expected = """
            alter entity E {
              add unique(a, b)
              add primary(a)
            }
            """;

        await AssertConvertsAndIsIdempotent("0002_rules.goml", before, expected);
    }

    [Test]
    public async Task Leaves_the_annotation_of_a_scalar_that_a_new_line_ends_on_the_scalar()
    {
        const string schema = """
            module app

            scalar Mail extending String @postgres::check(mail != "x", name: "mail_scalar")
            entity E {
              id: Int @primary
              mail: Mail
            }
            """;

        await AssertLeftAsItIs("scalar_rule.goql", schema);
    }

    [Test]
    public async Task Leaves_CSharp_messages_that_begin_as_a_declaration_does()
    {
        const string code = """
            public static class Messages
            {
                public const string Module = "module app was not found";
                public const string Twice = "module app entity Item not found";
                public const string Entity = "entity Item not found, retry";
                public const string Insert = "insert Item failed; retry";
                public const string Scalar = "scalar Code extending String is taken";
                public const string Session = "session user: token expired";
                public const string Alias = "alias Name = value expected";
                public const string Function = "function f(x): result expected";
                public const string Keep = "keep entity Item because it has rows";
                public const string Drop = "drop module app was cancelled";
                public const string Rename = "rename entity Item to Other failed";
                public const string Let = "let a = b and then c d";
                public const string Transaction = "without transaction the data is lost";
            }
            """;

        await AssertLeftAsItIs("Messages.cs", code);
    }

    [Test]
    [Arguments("external entity a.U { id: Int @primary }")]
    [Arguments("external @table(\"u\") entity a.U { id: Int @primary }")]
    [Arguments("external entity U { id: Int @primary }")]
    public async Task Separates_an_external_entity_from_the_statement_before_it(string statement)
    {
        const string first = "create entity a.A { id: Int @primary }";

        await AssertConvertsAndIsIdempotent(
            "0001_init.goml",
            $"{first} {statement}",
            $"{first}; {statement}"
        );
    }

    [Test]
    public async Task Leaves_a_migration_that_would_only_lose_its_end_semicolons()
    {
        await AssertLeftAsItIs(
            "0001_init.goml",
            "module app;\ncreate entity A {\n  id: Int @primary; // the key\n  name: String;\n};\n"
                + "create entity B { id: Int @primary; }\n"
        );
    }

    [Test]
    public async Task Converts_a_migration_that_has_a_comma_beside_its_end_semicolons()
    {
        await AssertConvertsAndIsIdempotent(
            "0001_init.goml",
            "module app;\ncreate entity A {\n  id: Int @primary,\n  name: String;\n};\n",
            "module app\ncreate entity A {\n  id: Int @primary\n  name: String\n}\n"
        );
    }

    private static async Task AssertLeftAsItIs(string name, string text)
    {
        var (exitCode, converted, output) = Run(name, text);

        await Assert.That(output).IsEqualTo(string.Empty);
        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(text);
    }

    [Test]
    public async Task Finds_only_the_forms_of_105_in_the_schemas_and_migrations_of_the_repository()
    {
        var root = RepositoryRoot();
        var copy = Directory.CreateTempSubdirectory("goodb-convert-090-all-");

        try
        {
            // A folder of its own as the root, so that the naming of a project is read from the copy alone.
            Directory.CreateDirectory(Path.Combine(copy.FullName, ".git"));
            var schemas = new List<string>();

            foreach (var source in FilesToCopy(new DirectoryInfo(root)))
            {
                var relative = Path.GetRelativePath(root, source.FullName).Replace('\\', '/');

                if (ShowsAnotherForm(relative))
                {
                    continue;
                }

                var target = Path.Combine(copy.FullName, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                source.CopyTo(target);

                if (source.Extension is ".goql" or ".goml")
                {
                    schemas.Add(relative);
                }
            }

            await Assert.That(schemas).IsNotEmpty();

            var before = schemas.ToDictionary(
                x => Path.Combine(copy.FullName, x),
                x => File.ReadAllLines(Path.Combine(copy.FullName, x))
            );

            Convert(copy.FullName);

            // Only a line with one of those forms may be another, and none comes or goes.
            foreach (var (path, lines) in before)
            {
                var after = File.ReadAllLines(path);

                await Assert.That(after.Length).IsEqualTo(lines.Length);

                var changed = lines
                    .Zip(after)
                    .Where(x => x.First != x.Second && !FormsOf105.IsMatch(x.First))
                    .Select(x => $"{path}: {x.First}");

                await Assert.That(changed).IsEmpty();
            }

            // Nothing is left for a second run, of these forms nor of the earlier ones.
            var (_, output) = Convert(copy.FullName);

            // The examples of the grammars have no schema that says what 'b.title' is.
            var said = output
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Where(x => !x.Contains("/tooling/grammar/") || !x.Contains("'.Contains'"));

            await Assert.That(said).IsEmpty();
        }
        finally
        {
            copy.Delete(recursive: true);
        }
    }

    // The highlight fixtures of the grammars keep the ';' and the refused lines that the grammars still have to colour.
    private static bool ShowsAnotherForm(string relative) =>
        relative.StartsWith("tooling/grammar/", StringComparison.Ordinal)
        && relative.Contains("/test/highlight/", StringComparison.Ordinal);

    // The schemas and migrations, and what says how a project names what is in the database.
    private static IEnumerable<FileInfo> FilesToCopy(DirectoryInfo directory)
    {
        foreach (var file in directory.EnumerateFiles())
        {
            if (
                file.Extension is ".goql" or ".goml" or ".csproj" or ".props" or ".targets"
                || file.Name == "migrations.lock"
            )
            {
                yield return file;
            }
        }

        var children = directory
            .EnumerateDirectories()
            .Where(x =>
                !x.Name.StartsWith('.') && x.Name is not ("bin" or "obj" or "node_modules")
            );

        foreach (var file in children.SelectMany(FilesToCopy))
        {
            yield return file;
        }
    }

    private static string RepositoryRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "../.."));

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

            var (exitCode, output) = Convert(file);

            return (exitCode, File.ReadAllText(file), output);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static (int ExitCode, string Output) Convert(string path)
    {
        var start = new ProcessStartInfo("dotnet", [ConverterTool.Executable, path])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        return process.ExitCode is 0 or 1
            ? (process.ExitCode, output)
            : throw new InvalidOperationException(output + error.GetAwaiter().GetResult());
    }
}
