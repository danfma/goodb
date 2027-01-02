using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// 105: tooling/convert-annotations writes the methods of a text, 'std::' and 'session::' as what a user declares.
public sealed class OneSyntaxConverterTests
{
    private const string Schema = """
        module shop

        session tenant: String
        alias Labels = Set<String>
        scalar Email extending String

        record Mark { note: String; tags: List<String> }

        trait Tagged { hints: List<String> }

        entity Author { id: Int @primary; name: String; mail: Email; emails: Set<String> }

        entity Book extending Tagged {
          id: Int @primary
          title: String
          subtitle: String?
          pages: Int
          author: Author
          editor: Author?
          tags: Set<String>
          labels: Labels
          names: Map<String, String>
          marks: List<Mark>(table: "marks")
          data: Bytes
          payload: Json
          at: DateTime
        }


        """;

    [Test]
    // Each row of the table, alone.
    [Arguments("b.title.ToUpper() == x", "upper(b.title) == x")]
    [Arguments("b.title.ToLower() == x", "lower(b.title) == x")]
    [Arguments("b.title.Trim() == x", "trim(b.title) == x")]
    [Arguments("b.title.StartsWith(x)", "starts_with(b.title, x)")]
    [Arguments("b.title.EndsWith(x)", "ends_with(b.title, x)")]
    [Arguments("b.title.Contains(x)", "contains(b.title, x)")]
    [Arguments("!b.title.Contains(x)", "!contains(b.title, x)")]
    [Arguments("b.title.Length > 1", "length(b.title) > 1")]
    [Arguments("b.data.Length > 1", "length(b.data) > 1")]
    [Arguments("b.data.Length() > 1", "length(b.data) > 1")]
    [Arguments("b.tags.Contains(x)", "x in b.tags")]
    [Arguments("!b.tags.Contains(x)", "x not in b.tags")]
    [Arguments("b.names.ContainsKey(x)", "has_key(b.names, x)")]
    [Arguments("!b.names.ContainsKey(x)", "!has_key(b.names, x)")]
    [Arguments("b.at < std::now()", "b.at < now()")]
    [Arguments("b.title == session::tenant", "b.title == session.tenant")]
    // Inside another call.
    [Arguments("b.title.StartsWith(x.ToUpper())", "starts_with(b.title, upper(x))")]
    [Arguments("b.title.StartsWith(x.ToLower())", "starts_with(b.title, lower(x))")]
    [Arguments("b.title.EndsWith(x.Trim())", "ends_with(b.title, trim(x))")]
    [Arguments("b.names.ContainsKey(b.title.Trim())", "has_key(b.names, trim(b.title))")]
    [Arguments("b.tags.Contains(b.title.Trim())", "trim(b.title) in b.tags")]
    [Arguments("!b.tags.Contains(x.ToUpper())", "upper(x) not in b.tags")]
    [Arguments("b.title.Contains(session::tenant)", "contains(b.title, session.tenant)")]
    [Arguments("same(b.title.Length, b.data.Length)", "same(length(b.title), length(b.data))")]
    [Arguments("same(b.title.StartsWith(x))", "same(starts_with(b.title, x))")]
    [Arguments("same(b.title.EndsWith(x))", "same(ends_with(b.title, x))")]
    [Arguments("same(b.title.Contains(x))", "same(contains(b.title, x))")]
    [Arguments("same(b.names.ContainsKey(x))", "same(has_key(b.names, x))")]
    [Arguments("same(b.tags.Contains(x), 1)", "same(x in b.tags, 1)")]
    [Arguments("same(!b.tags.Contains(x), 1)", "same(x not in b.tags, 1)")]
    [Arguments("same(std::now())", "same(now())")]
    // In a chain.
    [Arguments("b.title.Trim().ToLower() == x", "lower(trim(b.title)) == x")]
    [Arguments("x.Trim().ToLower().Contains(\"a\")", "contains(lower(trim(x)), \"a\")")]
    [Arguments("b.title.Trim().Length > 0", "length(trim(b.title)) > 0")]
    // '?.' before a method goes away, and that of the path stays.
    [Arguments("b.editor?.name.ToUpper() == x", "upper(b.editor?.name) == x")]
    [Arguments("b.subtitle?.ToUpper() == x", "upper(b.subtitle) == x")]
    [Arguments("b.editor?.emails.Contains(x)", "x in b.editor?.emails")]
    // The parentheses of what it is called on stay, since the SQL has them too.
    [Arguments("(b.title + x).ToUpper() == x", "upper((b.title + x)) == x")]
    [Arguments("(b.pages as String).Length > 1", "length((b.pages as String)) > 1")]
    [Arguments("(b.subtitle ?? x).Contains(x)", "contains((b.subtitle ?? x), x)")]
    [Arguments(
        "(from a in Author take 1 select a.name).ToUpper() == x",
        "upper((from a in Author take 1 select a.name)) == x"
    )]
    [Arguments("\"abc\".EndsWith(x)", "ends_with(\"abc\", x)")]
    [Arguments("hull(b.title, x).Trim() == x", "trim(hull(b.title, x)) == x")]
    // 'in' binds as a comparison does.
    [Arguments("b.tags.Contains(x) == true", "(x in b.tags) == true")]
    [Arguments("true == b.tags.Contains(x)", "true == (x in b.tags)")]
    [Arguments("b.tags.Contains(x) is not null", "(x in b.tags) is not null")]
    [Arguments("b.tags.Contains(x ?? \"\")", "(x ?? \"\") in b.tags")]
    [Arguments("b.tags.Contains(b.pages > 1 ? x : \"\")", "(b.pages > 1 ? x : \"\") in b.tags")]
    [Arguments("b.tags.Contains(x + \"a\")", "x + \"a\" in b.tags")]
    [Arguments("!(b.tags.Contains(x))", "!(x in b.tags)")]
    [Arguments("b.tags.Contains(x) && b.pages > 1", "x in b.tags && b.pages > 1")]
    // Texts and comments are not read.
    [Arguments("b.title == \"a.Trim() std::now()\"", "b.title == \"a.Trim() std::now()\"")]
    [Arguments("b.title.Contains(\"x.Trim()\")", "contains(b.title, \"x.Trim()\")")]
    [Arguments(
        "b.title == x // b.title.Trim() session::tenant",
        "b.title == x // b.title.Trim() session::tenant"
    )]
    [Arguments(
        "b.title /* a */ . /* b */ Trim( /* c */ ) == x",
        "trim(b.title /* a */  /* b */  /* c */ ) == x"
    )]
    [Arguments("b.title\n    .Trim()\n    .ToLower() == x", "lower(trim(b.title)) == x")]
    [Arguments("b.title // why\n    .Contains(x)", "contains(b.title, // why\n     x)")]
    [Arguments("b.title.Contains(\n    x\n  )", "contains(b.title,\n    x\n  )")]
    [Arguments("b.tags.Contains(\n    x\n  )", "(x in b.tags)")]
    [Arguments("b.tags.Contains(x /* why */)", "x /* why */ in b.tags")]
    [Arguments("b.tags.Contains(x // why\n  )", "(x // why\n   in b.tags)")]
    // A part of a date is a part of the value.
    [Arguments("(b.at in zone \"UTC\").date.year == 1", "(b.at in zone \"UTC\").date.year == 1")]
    public async Task Rewrites_each_form_and_a_second_run_changes_nothing(
        string before,
        string after
    )
    {
        using var folder = new Folder();
        var file = folder.Write("units.goql", UnitOf(before));

        var (exitCode, output) = folder.Convert();

        await Assert.That(output).DoesNotContain("left as it was");
        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(File.ReadAllText(file)).IsEqualTo(UnitOf(after));

        var (_, second) = folder.Convert();

        await Assert.That(second).IsEmpty();
        await Assert.That(File.ReadAllText(file)).IsEqualTo(UnitOf(after));
    }

    [Test]
    // A parameter, a record, a binding, a shape, an item, a row of a collection and a member of a trait.
    [Arguments("where all_tags.Contains(b.title)", "where b.title in all_tags")]
    [Arguments("where m.tags.Contains(x)", "where x in m.tags")]
    [Arguments("where m.note.Contains(x)", "where contains(m.note, x)")]
    [Arguments("let t = b.tags where t.Contains(x)", "let t = b.tags where x in t")]
    [Arguments("let t = b.title where t.Contains(x)", "let t = b.title where contains(t, x)")]
    [Arguments(
        "let t = x + b.title where t.Contains(x)",
        "let t = x + b.title where contains(t, x)"
    )]
    [Arguments("where b.names[x].Contains(x)", "where contains(b.names[x], x)")]
    [Arguments("where b.labels.Contains(x)", "where x in b.labels")]
    [Arguments("where b.hints.Contains(x)", "where x in b.hints")]
    [Arguments("where b.author.mail.Contains(x)", "where contains(b.author.mail, x)")]
    [Arguments(
        "where any(from t in b.tags where t.Contains(x))",
        "where any(from t in b.tags where contains(t, x))"
    )]
    [Arguments(
        "where any(from k in b.marks where k.tags.Contains(x) || k.note.Contains(x))",
        "where any(from k in b.marks where x in k.tags || contains(k.note, x))"
    )]
    [Arguments(
        "let r = (from a in Author select { a.name; all = a.emails }) where any(from a in r where a.all.Contains(x) && a.name.Contains(x))",
        "let r = (from a in Author select { a.name; all = a.emails }) where any(from a in r where x in a.all && contains(a.name, x))"
    )]
    [Arguments(
        "where any(from b in Author where b.emails.Contains(x)) && b.title.Contains(x)",
        "where any(from b in Author where x in b.emails) && contains(b.title, x)"
    )]
    [Arguments(
        "group b by b.title, kind = b.pages into g where g.title.Contains(x)",
        "group b by b.title, kind = b.pages into g where contains(g.title, x)"
    )]
    [Arguments(
        "where (b.payload[\"a\"] as String).Contains(x)",
        "where contains((b.payload[\"a\"] as String), x)"
    )]
    // A path alone names its field, and what reads the field follows the new name.
    [Arguments("select { b.id; b.title.Length }", "select { b.id; length = length(b.title) }")]
    [Arguments(
        "select {\n    b.data.Length\n    b.id\n  }",
        "select {\n    length = length(b.data)\n    b.id\n  }"
    )]
    [Arguments(
        "group b by b.title.Length, b.pages into g where g.Length > 1 order by g.Length select { g.Length; n = count(g) }",
        "group b by length = length(b.title), b.pages into g where g.length > 1 order by g.length select { g.length; n = count(g) }"
    )]
    [Arguments(
        "let r = (from a in Author select { a.name.Length }) where any(from a in r where a.Length > 1)",
        "let r = (from a in Author select { length = length(a.name) }) where any(from a in r where a.length > 1)"
    )]
    [Arguments(
        "let r = (from a in Author select { Length = a.id }) where any(from a in r where a.Length > 1)",
        "let r = (from a in Author select { Length = a.id }) where any(from a in r where a.Length > 1)"
    )]
    [Arguments("order by b.title.Length, b.id", "order by length(b.title), b.id")]
    public async Task Tells_a_text_from_a_collection_by_the_schema(string before, string after)
    {
        using var folder = new Folder();
        folder.Write("shop.csproj", "<Project />");
        folder.Write("schema/tables.goql", Schema);
        var file = folder.Write("units/reads.goql", "module shop\n\n" + QueryOf(before));

        var (exitCode, output) = folder.Convert();

        await Assert.That(output).DoesNotContain("left as it was");
        await Assert.That(exitCode).IsEqualTo(0);

        await Assert.That(File.ReadAllText(file)).IsEqualTo("module shop\n\n" + QueryOf(after));
    }

    [Test]
    [Arguments("select { b.id; length = length(b.title) }")]
    [Arguments("group b by length = length(b.title) into g select { g.length; n = count(g) }")]
    public async Task The_name_that_a_field_gets_is_the_same_in_CSharp(string converted)
    {
        const string book =
            "module shop\nentity Book { id: Int @primary; title: String }\nquery q() { from b in Book ";

        var generated = Generated(book + converted + " }");

        await Assert.That(generated).Contains("int Length");
    }

    [Test]
    [Arguments("where b.unknown.Contains(x)", "it is not known whether '.Contains'")]
    [Arguments("where stranger.Contains(x)", "it is not known whether '.Contains'")]
    [Arguments("where (b.tags).Contains(x)", "'in' takes a collection by its path alone")]
    [Arguments("where b.pages.Contains(x)", "neither a text nor a collection")]
    [Arguments("where b.names.Contains(x)", "neither a text nor a collection")]
    [Arguments("where b.title.Contains(x, x)", "does not take what is given to it")]
    [Arguments("where b.title.Trim(x) == x", "does not take what is given to it")]
    [Arguments("where b.payload[\"a\"] as String.Length > 1", "is not read as a call of a value")]
    [Arguments("select { b.title.Length; length = b.pages }", "another one is called 'length'")]
    [Arguments("select { b.id; b.unknown.Length }", "it is not known whether 'Length'")]
    public async Task Leaves_what_it_cannot_tell_and_names_the_place(string clause, string reason)
    {
        using var folder = new Folder();
        folder.Write("tables.goql", Schema);
        var text = "module shop\n\n" + QueryOf(clause);
        var file = folder.Write("units.goql", text);

        var (exitCode, output) = folder.Convert();

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(File.ReadAllText(file)).IsEqualTo(text);
        await Assert.That(output).Contains("units.goql:5: left as it was: ");
        await Assert.That(output).Contains(reason);
    }

    [Test]
    public async Task Leaves_a_member_that_is_called_Length()
    {
        const string text = """
            module shop

            entity Plank { id: Int @primary; Length: Int; next: Plank? }

            query long() { from p in Plank where p.Length > 1 && p.next.Length > 2 select p }
            """;

        using var folder = new Folder();
        var file = folder.Write("planks.goql", text);

        await Assert.That(folder.Convert().ExitCode).IsEqualTo(0);
        await Assert.That(File.ReadAllText(file)).IsEqualTo(text);
    }

    [Test]
    public async Task Reads_a_name_of_another_module_and_leaves_one_that_two_have()
    {
        using var folder = new Folder();
        folder.Write("shop.csproj", "<Project />");
        folder.Write(
            "a.goql",
            "module first\nentity Box { id: Int @primary; marks: Set<String> }\n"
        );

        folder.Write(
            "b.goql",
            "module second\nentity Box { id: Int @primary; marks: String }\nentity Lid { id: Int @primary; marks: Set<String>; box: first.Box }\n"
        );

        var file = folder.Write(
            "c.goql",
            """
            module third
            query a(x: String) { from b in first.Box where b.marks.Contains(x) select b }
            query b(x: String) { from b in second.Box where b.marks.Contains(x) select b }
            query c(x: String) { from l in Lid where l.box.marks.Contains(x) select l }
            query d(x: String) { from b in Box where b.marks.Contains(x) select b }
            """
        );

        var (exitCode, output) = folder.Convert();

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(output).Contains("c.goql:5: left as it was");

        await Assert
            .That(File.ReadAllText(file))
            .IsEqualTo(
                """
                module third
                query a(x: String) { from b in first.Box where x in b.marks select b }
                query b(x: String) { from b in second.Box where contains(b.marks, x) select b }
                query c(x: String) { from l in Lid where x in l.box.marks select l }
                query d(x: String) { from b in Box where b.marks.Contains(x) select b }
                """
            );
    }

    [Test]
    public async Task Writes_std_only_where_the_module_has_a_function_of_the_name()
    {
        using var folder = new Folder();
        folder.Write("shop.csproj", "<Project />");

        folder.Write(
            "functions.goql",
            """
            module shop
            function lower(value: String): String = "lower"
            function now(): DateTime = "now"
            function contains(a: String, b: String): Bool = "holds"
            """
        );

        var own = folder.Write(
            "own.goql",
            """
            module shop
            entity Item { id: Int @primary; code: String; tags: Set<String>; at: DateTime @default(std::now()) }
            query q(x: String) { from i in Item where i.code.ToLower() == lower(x.ToUpper()) && i.code.Contains(x) && i.tags.Contains(x) && i.at < std::now() select i }
            """
        );

        var other = folder.Write(
            "other.goql",
            """
            module yard
            entity Pile { id: Int @primary; code: String; at: DateTime @default(std::now()) }
            query q(x: String) { from p in Pile where p.code.ToLower() == x && p.code.Contains(x) select p }
            """
        );

        await Assert.That(folder.Convert().ExitCode).IsEqualTo(0);

        await Assert
            .That(File.ReadAllText(own))
            .IsEqualTo(
                """
                module shop
                entity Item { id: Int @primary; code: String; tags: Set<String>; at: DateTime @default(std.now()) }
                query q(x: String) { from i in Item where std.lower(i.code) == lower(upper(x)) && std.contains(i.code, x) && x in i.tags && i.at < std.now() select i }
                """
            );

        await Assert
            .That(File.ReadAllText(other))
            .IsEqualTo(
                """
                module yard
                entity Pile { id: Int @primary; code: String; at: DateTime @default(now()) }
                query q(x: String) { from p in Pile where lower(p.code) == x && contains(p.code, x) select p }
                """
            );
    }

    [Test]
    public async Task Leaves_a_session_value_where_the_name_session_would_be_another_thing()
    {
        const string text = """
            module shop
            session who: String
            entity Session { id: Int @primary; owner: String }
            entity Ticket {
              id: Int @primary
              session: Session
              owner: String @default(session::who)
              rules { postgres::policy(owner == session::who) }
            }
            query q() { from session in Session where session.owner == session::who select session }
            query r() { from t in Ticket where t.session.owner == session::who select t }
            """;

        using var folder = new Folder();
        var file = folder.Write("sessions.goql", text);
        var (exitCode, output) = folder.Convert();

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert
            .That(output)
            .Contains("sessions.goql:8: left as it was: the entity has a member");
        await Assert.That(output).Contains("sessions.goql:10: left as it was: 'session' is a row");

        await Assert
            .That(File.ReadAllText(file))
            .IsEqualTo(
                text.Replace("@default(session::who)", "@default(session.who)")
                    .Replace("t.session.owner == session::who", "t.session.owner == session.who")
            );
    }

    [Test]
    public async Task Leaves_the_policy_of_a_trait_that_an_entity_with_a_member_session_takes()
    {
        const string text = """
            module shop
            session who: String
            trait Owned { owner: String; rules { postgres::policy(owner == session::who) } }
            entity Ticket extending Owned { id: Int @primary; session: Int }
            """;

        using var folder = new Folder();
        var file = folder.Write("sessions.goql", text);

        await Assert.That(folder.Convert().ExitCode).IsEqualTo(1);
        await Assert.That(File.ReadAllText(file)).IsEqualTo(text);
    }

    [Test]
    public async Task Rewrites_writes_and_what_they_give()
    {
        using var folder = new Folder();
        folder.Write("tables.goql", Schema);

        var file = folder.Write(
            "writes.goql",
            """
            module shop

            mutation m(id: Int, title: String) {
              with a = (insert Author n { n.id = id; n.name = title.Trim() } returning n.name)
              update Book b where b.tags.Contains(title) && a.Contains(title) set { b.title = b.title.ToUpper(); b.at ??= std::now() }
              delete Author b where b.name.Contains(title) && b.emails.Contains(session::tenant)
            }
            """
        );

        await Assert.That(folder.Convert().ExitCode).IsEqualTo(0);

        await Assert
            .That(File.ReadAllText(file))
            .IsEqualTo(
                """
                module shop

                mutation m(id: Int, title: String) {
                  with a = (insert Author n { n.id = id; n.name = trim(title) } returning n.name)
                  update Book b where title in b.tags && contains(a, title) set { b.title = upper(b.title); b.at ??= now() }
                  delete Author b where contains(b.name, title) && session.tenant in b.emails
                }
                """
            );
    }

    [Test]
    public async Task Rewrites_a_migration_against_those_before_it()
    {
        using var folder = new Folder();

        folder.Write(
            "0001_init.goml",
            """
            create module shop
            create session tenant: String
            create entity Item {
              id: Int @primary
              code: String @default(session::tenant)
              tags: Set<String>
              kind: String
              at: DateTime @default(std::now())
              rules { postgres::policy(code == session::tenant) }
            }
            """
        );

        var second = folder.Write(
            "0002_change.goml",
            """
            module shop
            create function trim(value: String): String = "trim"
            alter entity Item {
              rename tags to labels
              drop kind
              add kind: Set<String>
              add seen: DateTime = std::now()
              add last: Int = 1
            }
            update Item i where i.labels.Contains("a") && !i.code.Contains("b") set { i.code = i.code.Trim().ToLower(); i.at = std::now() }
            postgres::sql { SELECT 'x.Trim() std::now()' }
            delete Item i where i.kind.Contains("a")
            """
        );

        var (exitCode, output) = folder.Convert();

        // It was a text and is a collection: the one name says two things in this folder.
        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(output).Contains("0002_change.goml:12: left as it was");

        await Assert
            .That(folder.Read("0001_init.goml"))
            .IsEqualTo(
                """
                create module shop
                create session tenant: String
                create entity Item {
                  id: Int @primary
                  code: String @default(session.tenant)
                  tags: Set<String>
                  kind: String
                  at: DateTime @default(now())
                  rules { postgres::policy(code == session.tenant) }
                }
                """
            );

        var converted = File.ReadAllText(second);

        await Assert
            .That(converted)
            .IsEqualTo(
                """
                module shop
                create function trim(value: String): String = "trim"
                alter entity Item {
                  rename tags to labels
                  drop kind
                  add kind: Set<String>
                  add seen: DateTime = now()
                  add last: Int = 1
                }
                update Item i where "a" in i.labels && !contains(i.code, "b") set { i.code = lower(std.trim(i.code)); i.at = now() }
                postgres::sql { SELECT 'x.Trim() std::now()' }
                delete Item i where i.kind.Contains("a")
                """
            );

        folder.Convert();

        await Assert.That(File.ReadAllText(second)).IsEqualTo(converted);
    }

    [Test]
    public async Task Rewrites_the_texts_of_a_CSharp_file_and_none_of_its_code()
    {
        const string text = """"
            using System.Linq;

            internal static class Schemas
            {
                private const string Tables = "module shop; entity Item { id: Int @primary; code: String; tags: Set<String> }";

                public static string Units(string member, string[] names) =>
                    Tables + $"query q(x: String) {{ from i in Item where i.tags.Contains({member}) && i.code.Contains(\"\u00e9\") select i }}";

                public const string Raw = """
                    query r(x: String) {
                      from i in Item
                      where i.code.Trim().ToLower() == "it's" && !i.tags.Contains(x) && i.code == session::tenant
                      select i
                    }
                    """;

                public const string Code = """
                    public static class Program
                    {
                        public static string Of(string value) => value.Trim().ToLower();
                    }
                    """;

                public static int Count(string value) => value.Trim().Length + "a b".Trim().Length;
            }
            """";

        using var folder = new Folder();
        var file = folder.Write("Schemas.cs", text);
        var (exitCode, output) = folder.Convert();

        await Assert.That(output).DoesNotContain("left as it was");
        await Assert.That(exitCode).IsEqualTo(0);

        await Assert
            .That(File.ReadAllText(file))
            .IsEqualTo(
                text.Replace("i.tags.Contains({member})", "{member} in i.tags")
                    .Replace(
                        "i.code.Contains(\\\"\\u00e9\\\")",
                        "contains(i.code, \\\"\\u00e9\\\")"
                    )
                    .Replace("i.code.Trim().ToLower() ==", "lower(trim(i.code)) ==")
                    .Replace("!i.tags.Contains(x)", "x not in i.tags")
                    .Replace("session::tenant", "session.tenant")
            );
    }

    [Test]
    public async Task Reads_the_quotes_inside_a_text_of_GoodbQL_as_a_part_of_it()
    {
        using var folder = new Folder();

        var file = folder.Write(
            "Cases.cs",
            "[Arguments(\"where b.title.Trim() == \\\"it's\\\" // the 'title'\")]\n"
        );

        await Assert.That(folder.Convert().ExitCode).IsEqualTo(0);

        await Assert
            .That(File.ReadAllText(file))
            .IsEqualTo("[Arguments(\"where trim(b.title) == \\\"it's\\\" // the 'title'\")]\n");
    }

    [Test]
    public async Task Reads_a_schema_that_has_earlier_forms_too()
    {
        using var folder = new Folder();
        folder.Write("shop.csproj", "<Project />");

        // The file that asks comes first, and the one that declares is not converted yet.
        var file = folder.Write(
            "a.goql",
            "module shop\nquery q(x: String) { from i in Item where i.tags.Contains(x) && i.name.Contains(x) select i }\n"
        );

        folder.Write(
            "z.goql",
            "module shop;\nentity Item { @primary id: Int; name: String { constraint unique; } tags: Set<String>; }\n"
        );

        await Assert.That(folder.Convert().ExitCode).IsEqualTo(0);

        await Assert
            .That(File.ReadAllText(file))
            .IsEqualTo(
                "module shop\nquery q(x: String) { from i in Item where x in i.tags && contains(i.name, x) select i }\n"
            );
    }

    [Test]
    // An expression alone may be of C#, a message is no code, and another text may have the function.
    [Arguments("\"value.Trim() == other\"", "may be no GoodbQL")]
    [Arguments("\"'session::x' has no value\"", "may be no GoodbQL")]
    // A message, a label, a key of a cache, a regular expression and the text of a log (#407).
    [Arguments("$\"session:: no where, {n}\"", "may be no GoodbQL")]
    [Arguments("\"session:: where\"", "may be no GoodbQL")]
    [Arguments("\"where session:: first\"", "may be no GoodbQL")]
    [Arguments("$\"session::{id}\"", "may be no GoodbQL")]
    [Arguments("\"session::user\"", "may be no GoodbQL")]
    [Arguments("\"session::user::42\"", "may be no GoodbQL")]
    [Arguments("\"<b>session::user</b>\"", "may be no GoodbQL")]
    [Arguments("\"std:: now() is late\"", "may be no GoodbQL")]
    [Arguments("\"session::tenant is required\"", "may be no GoodbQL")]
    [Arguments("\"Set session::tenant.\"", "may be no GoodbQL")]
    [Arguments("\"No session::tenant for {Name}\"", "may be no GoodbQL")]
    [Arguments("\"Removed from cart in session::store\"", "may be no GoodbQL")]
    [Arguments("\"from cart in progress: session::store\"", "may be no GoodbQL")]
    [Arguments("\"query failed (session::store)\"", "may be no GoodbQL")]
    [Arguments("\"query failed {Reason} session::store\"", "may be no GoodbQL")]
    [Arguments("@\"^session::tenant$\"", "may be no GoodbQL")]
    [Arguments("@\"session::tenant == \\w+\"", "may be no GoodbQL")]
    [Arguments("\"value.Trim() when empty\"", "may be no GoodbQL")]
    [Arguments("\"value.Trim() is not set\"", "may be no GoodbQL")]
    [Arguments("\"value.Trim() is null\"", "may be no GoodbQL")]
    [Arguments("\"order value.Trim()\"", "may be no GoodbQL")]
    [Arguments("\"set value.Trim() first\"", "may be no GoodbQL")]
    [Arguments("\"where value.Trim() fails\"", "may be no GoodbQL")]
    // SQL casts a column of the name with the same two colons (#471).
    [Arguments("\"select session::text from visit where n = 1\"", "may be no GoodbQL")]
    [Arguments("\"SELECT * FROM \\\"Visit\\\" WHERE session::int > 1\"", "may be no GoodbQL")]
    [Arguments("\"select * from \\\"Visit\\\" v where v.n = session::int\"", "may be no GoodbQL")]
    [Arguments("$\"select session::text from {table}\"", "may be no GoodbQL")]
    [Arguments("\"select v.n from visit v where v.n = session::int\"", "may be no GoodbQL")]
    [Arguments("\"insert into log (s) select session::uuid\"", "may be no GoodbQL")]
    [Arguments("\"update Visit v set n = session::int where v.id = 1\"", "may be no GoodbQL")]
    [Arguments("\"delete from visit where lower(session::text) = name\"", "may be no GoodbQL")]
    [Arguments("\"where session::uuid = @id\"", "may be no GoodbQL")]
    [Arguments("\"select i.Length from \\\"Item\\\" i where i.id = 1\"", "may be no GoodbQL")]
    [Arguments("\"where b.title.Contains(x)\"", "it is not known whether '.Contains'")]
    [Arguments(
        "\"function lower(value: String): String = \\\"f\\\"\", \"from b in Book where b.title.ToLower() == x select b\"",
        "another text of this file declares a function 'lower'"
    )]
    public async Task Leaves_a_text_of_CSharp_that_is_not_sure_to_be_GoodbQL(
        string literals,
        string reason
    )
    {
        var text = $"[Arguments({literals})]\n";
        using var folder = new Folder();
        var file = folder.Write("Cases.cs", text);
        var (exitCode, output) = folder.Convert();

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(output).Contains("Cases.cs:1: left as it was");
        await Assert.That(output).Contains(reason);
        await Assert.That(File.ReadAllText(file)).IsEqualTo(text);
    }

    [Test]
    [Arguments("\"b.code == session::tenant\"")]
    [Arguments("$\"b.code == session::{name}\"")]
    [Arguments("\"b.code = session::tenant\"")]
    [Arguments("\"b.code += session::tenant\"")]
    [Arguments("\"b.at in zone session::zone\"")]
    [Arguments("\"lower(session::tenant)\"")]
    [Arguments("\"@default(session::tenant)\"")]
    [Arguments("\"where session::tenant is not null\"")]
    [Arguments("\"let t = session::tenant\"")]
    [Arguments("\"from b in Book where b.code == session::tenant select b\"")]
    [Arguments("\"query q { from b in Book where b.code == session::tenant select b }\"")]
    // A parameter with the name 'from', after the 'select' of another unit.
    [Arguments(
        "\"query q { from b in Book select b } query r(from: Int) { from b in Book where b.code == session::tenant && b.n > from select b }\""
    )]
    public async Task Rewrites_a_session_value_where_a_text_of_CSharp_reads_as_GoodbQL(
        string literal
    )
    {
        using var folder = new Folder();
        var file = folder.Write("Cases.cs", $"[Arguments({literal})]\n");

        await Assert.That(folder.Convert().ExitCode).IsEqualTo(0);

        await Assert
            .That(File.ReadAllText(file))
            .IsEqualTo($"[Arguments({literal.Replace("session::", "session.")})]\n");
    }

    [Test]
    public async Task Rewrites_the_blocks_the_comments_and_the_code_spans_of_a_page()
    {
        const string text = """
            # Items

            `session::tenant` and `std::now()` are read by a unit; session::tenant here is a sentence.

            <!-- example:goql
            entity Item { id: Int @primary; tags: Set<String>; code: String @default(session::tenant) }
            -->
            ```goql
            query q(x: String) { from i in Item where i.tags.Contains(x) select i }
            ```

            ```csharp
            var name = value.Trim();
            ```

            | `where i.code.Trim() == x` | `postgres::policy(code == session::tenant)` |
            """;

        using var folder = new Folder();
        var file = folder.Write("page.md", text);
        var (exitCode, _) = folder.Convert();

        await Assert.That(exitCode).IsEqualTo(0);

        await Assert
            .That(File.ReadAllText(file))
            .IsEqualTo(
                text.Replace("`session::tenant`", "`session.tenant`")
                    .Replace("`std::now()`", "`now()`")
                    .Replace("@default(session::tenant)", "@default(session.tenant)")
                    .Replace("i.tags.Contains(x)", "x in i.tags")
                    .Replace("i.code.Trim()", "trim(i.code)")
                    .Replace("(code == session::tenant)", "(code == session.tenant)")
            );
    }

    [Test]
    public async Task Leaves_a_file_whose_parentheses_do_not_close()
    {
        const string text =
            "module shop\nquery q() { from b in Book where (b.title.Trim() == x select b }\n";
        using var folder = new Folder();
        var file = folder.Write("broken.goql", text);

        await Assert.That(folder.Convert().ExitCode).IsEqualTo(1);
        await Assert.That(File.ReadAllText(file)).IsEqualTo(text);
    }

    private static string Generated(string schema)
    {
        var driver = GeneratorTestHarness.CreateUntrackedDriver(
            new TestAdditionalText("/schema/shop.goql", schema)
        );

        var result = driver.RunGenerators(CSharpCompilation.Create("Shop")).GetRunResult();

        return result.Diagnostics.IsEmpty
            ? string.Concat(result.GeneratedTrees.Select(x => x.ToString()))
            : throw new InvalidOperationException(string.Join('\n', result.Diagnostics));
    }

    private static string UnitOf(string condition) => Schema + QueryOf("where " + condition);

    private static string QueryOf(string clause)
    {
        var select =
            clause.StartsWith("select", StringComparison.Ordinal)
            || clause.Contains("select { g.", StringComparison.Ordinal)
                ? ""
                : "\n  select b";

        return $$"""
            query q(x: String, all_tags: List<String>, m: Mark) {
              from b in Book
              {{clause}}{{select}}
            }

            """;
    }

    /// <summary>A folder of its own, which the converter takes whole.</summary>
    private sealed class Folder : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory(
            "goodb-convert-105-"
        );

        public string Write(string name, string text)
        {
            var path = Path.Combine(_directory.FullName, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);

            return path;
        }

        public string Read(string name) =>
            File.ReadAllText(Path.Combine(_directory.FullName, name));

        public (int ExitCode, string Output) Convert()
        {
            var start = new ProcessStartInfo(
                "dotnet",
                [ConverterTool.Executable, _directory.FullName]
            )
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

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
