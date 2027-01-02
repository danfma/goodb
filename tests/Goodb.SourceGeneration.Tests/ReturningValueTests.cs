using System;
using System.Linq;
using System.Text.RegularExpressions;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>returning</c> takes what a <c>select</c> takes, where the value is of the written row (127).</summary>
public sealed class ReturningValueTests
{
    private const string Extensions = """
        function new_id(): Uuid = postgres::"pg_catalog.uuidv7", sqlite::"new_id"
        function slug(value: String): String = postgres::"app.slug", sqlite::"slug"
        extension Article {
          net: Decimal { this.price * 2 }
          kept: Int @stored { this.words + 1 }
        }

        """;

    private const string Update =
        "mutation m(id: Uuid, by: Int, maybe: Int?) { update Article a where a.id == id set { a.words = 1 } returning one ";

    [Test]
    [Arguments("{ n = a.words }")]
    [Arguments("{ a.id; n = a.words - 1 }")]
    [Arguments("{ n = a.words; a.id }")]
    [Arguments("{\n a.id\n n = 1\n }")]
    [Arguments("{ a.writer.id; article_id = a.id }")]
    [Arguments("{ key = a.writer; other = a.editor; part = a.editor.id }")]
    [Arguments("{ n = a.words * by }")]
    [Arguments("{ n = a.words + (maybe ?? 0) }")]
    [Arguments("{ n = lower(a.title) }")]
    [Arguments("{ n = length(a.title) }")]
    [Arguments("{ n = a.words > 1 ? a.title : \"none\" }")]
    [Arguments("{ n = a.rating ?? 1.5 }")]
    [Arguments("{ n = a.rating }")]
    [Arguments("{ n = a.rating * 2 }")]
    [Arguments("{ n = a.price * 2 }")]
    [Arguments("{ n = a.words as Long }")]
    [Arguments("{ n = a.done && a.words > 1 }")]
    [Arguments("{ n = a.rating is null }")]
    [Arguments("{ n = (a.created in zone \"UTC\").date }")]
    [Arguments("{ a.net; a.kept; a.id }")]
    [Arguments("{ n = a.net + 1 }")]
    [Arguments("{ n = slug(a.title) }")]
    [Arguments("{ n = now() }")]
    [Arguments("{ n = new_id() }")]
    public async Task A_list_has_the_record_of_a_select_of_the_same(string list)
    {
        var mutation = Extensions + Update + list + " }";

        var query =
            Extensions
            + "query m(id: Uuid, by: Int, maybe: Int?) { from a in Article where a.id == id select one "
            + list
            + " }";

        await Assert.That(UnitRun.Diagnostics(mutation)).IsEquivalentTo(UnitRun.Diagnostics(query));

        await Assert
            .That(Record(mutation))
            .IsNotEmpty()
            .Because(string.Join("\n", UnitRun.Diagnostics(mutation)))
            .And.IsEqualTo(Record(query));
    }

    [Test]
    [Arguments("lower(a.title)", "string")]
    [Arguments("a.words + 1", "int")]
    [Arguments("a.words\n + 1", "int")]
    [Arguments("a.words ?? 1", "")]
    [Arguments("a.words > 1", "bool")]
    [Arguments("a.words > 1 ? 1 : 2", "int")]
    [Arguments("a.words as Long", "long")]
    [Arguments("-a.words", "int")]
    [Arguments("!a.done", "bool")]
    [Arguments("(a.words)", "int")]
    [Arguments("a.done && a.words > 1", "bool")]
    [Arguments("a.title is null", "")]
    [Arguments("true", "bool")]
    [Arguments("1", "int")]
    [Arguments("\"x\"", "string")]
    [Arguments("a.net", "decimal")]
    [Arguments("a.kept", "int")]
    [Arguments("slug(a.title)", "string")]
    [Arguments("by", "int")]
    public async Task A_computed_value_alone_is_what_a_select_gives(string value, string type)
    {
        var diagnostics = UnitRun.Diagnostics(Extensions + Update + value + " }");

        // What a 'select' refuses is refused here in its words.
        await Assert
            .That(diagnostics)
            .IsEquivalentTo(
                UnitRun.Diagnostics(
                    Extensions
                        + "query m(id: Uuid, by: Int, maybe: Int?) { from a in Article where a.id == id select one "
                        + value
                        + " }"
                )
            );

        if (type.Length > 0)
        {
            await Assert
                .That(UnitRun.Generated(Extensions + Update + value + " }"))
                .Contains($"ValueTask<{type}?> M(");
        }
    }

    [Test]
    public async Task A_column_is_asked_for_once_and_a_computed_value_where_it_stands()
    {
        var generated = UnitRun.Generated(
            Update + "{ a.id; article_id = a.id; twice = a.words * 2; part = a.writer.id } }"
        );

        await Assert.That(generated).Contains("RETURNING \"id\", \"words\" * $3, \"writer_id\"");
    }

    [Test]
    [Arguments("{ n = a.writer.name }", "a.writer.name", "a.writer")]
    [Arguments("{ n = lower(a.writer.name) }", "a.writer.name", "a.writer")]
    [Arguments("lower(a.writer.name)", "a.writer.name", "a.writer")]
    public async Task What_needs_another_row_is_refused(string returning, string path, string key)
    {
        var diagnostic = UnitRun
            .Diagnostics(Extensions + Update + returning + " }")
            .Single(x => !x.StartsWith("ORM066", StringComparison.Ordinal));

        await Assert
            .That(diagnostic)
            .StartsWith("ORM065")
            .And.Contains($"'{path}' is not in the row")
            .And.Contains($"as '{key}'")
            .And.Contains("read it in a query");
    }

    [Test]
    [Arguments("{ n = count(a.tags) }", "ORM612 'count(a.tags)':")]
    [Arguments("{ n = count(from b in Article) }", "ORM612 'count':")]
    [Arguments("count(from b in Article)", "ORM612 'count':")]
    [Arguments("{ n = (from b in Article select b.id) }", "ORM140 'from':")]
    [Arguments("{ n = a.tags }", "ORM065 'tags':")]
    [Arguments("{ a.tags }", "ORM065 'tags':")]
    [Arguments("a.tags", "ORM065 'tags':")]
    public async Task What_reads_other_rows_is_refused_once(string returning, string refusal)
    {
        var diagnostics = UnitRun.Diagnostics(Update + returning + " }");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith(refusal);
    }

    [Test]
    public async Task The_path_that_leaves_the_row_is_the_one_that_is_told()
    {
        var diagnostics = UnitRun.Diagnostics(
            Update + "{ n = (a.editor.id is null ? 1 : 2) + length(a.writer.name) } }"
        );

        await Assert
            .That(diagnostics.Single())
            .StartsWith("ORM065")
            .And.Contains("'a.writer.name' is not in the row");
    }

    [Test]
    [Arguments("session.tenant", "ValueTask<int?> M(")]
    [Arguments("{ a.id; tenant = session.tenant }", "int Tenant")]
    [Arguments("{ a.id; asked = by }", "int Asked")]
    [Arguments("by", "ValueTask<int?> M(")]
    public async Task A_value_of_the_caller_is_taken_as_a_select_takes_it(
        string returning,
        string expected
    )
    {
        const string session = "session tenant: Int\n";

        var query =
            session
            + "query m(id: Uuid, by: Int) { from a in Article where a.id == id select one "
            + returning
            + " }";

        await Assert.That(UnitRun.Diagnostics(query)).IsEmpty();
        await Assert.That(UnitRun.Diagnostics(session + Update + returning + " }")).IsEmpty();

        await Assert
            .That(UnitRun.Generated(session + Update + returning + " }"))
            .Contains(expected);
    }

    // The statement that reads the kept rows alone binds them, and the unit still checks them before it sends anything.
    [Test]
    [Arguments("")]
    [Arguments("update Tag t where t.label == \"y\" set { t.label = \"x\" }")]
    public async Task What_only_the_read_of_kept_rows_binds_is_checked_first(string before)
    {
        var unit =
            "session tenant: Int\nrecord NewTag { id: Uuid; label: String; article: Article }\n"
            + "mutation m(items: List<NewTag>, since: DateTime) { atomic {\n"
            + before
            + "\n insert Tag t from i in items matched by t.id { t.id = i.id; t.label = i.label; t.article = i.article } else keep"
            + " returning { t.id; mine = length(t.label) == session.tenant; late = now() > since }\n } }";

        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
        await Assert.That(UnitRun.CompileErrors(unit)).IsEmpty();

        var generated = UnitRun.Generated(unit);
        var statements = before.Length == 0 ? 2 : 3;

        await Assert
            .That(generated.Split("UnitReadsSessionValues = true").Length - 1)
            .IsEqualTo(statements);

        await Assert
            .That(generated.IndexOf("UtcInstant.From(since);", StringComparison.Ordinal))
            .IsPositive()
            .And.IsLessThan(
                generated.IndexOf("UnitReadsSessionValues = true", StringComparison.Ordinal)
            );
    }

    [Test]
    [Arguments("{ a.words + 1 }")]
    [Arguments("{ lower(a.title) }")]
    [Arguments("{\n a.id\n (a.words)\n }")]
    public async Task A_computed_value_of_a_list_is_told_to_have_a_name(string returning)
    {
        var diagnostics = UnitRun.Diagnostics(Update + returning + " }");

        await Assert
            .That(diagnostics.Single())
            .Contains("a computed member is named, as in 'total = …'");
    }

    [Test]
    public async Task A_name_without_braces_is_told_to_have_them()
    {
        var diagnostics = UnitRun.Diagnostics(Update + "n = a.words }");

        await Assert
            .That(diagnostics.Single())
            .StartsWith("ORM001 'n':")
            .And.Contains("write 'returning { n = … }'");
    }

    [Test]
    public async Task A_list_after_the_row_is_told_to_stand_alone()
    {
        var diagnostics = UnitRun.Diagnostics(Update + "a { id } }");

        await Assert
            .That(diagnostics.Single())
            .StartsWith("ORM001 '{':")
            .And.Contains("write 'returning { a.… }'");
    }

    [Test]
    [Arguments("a.rating * 2", "returning one { name = a.rating * 2 }")]
    [Arguments("a.rating", "returning one { a.rating }")]
    [Arguments("a.editor.id", "returning one { a.editor.id }")]
    public async Task A_value_that_may_be_missing_cannot_tell_a_missing_row(
        string value,
        string advised
    )
    {
        var diagnostics = UnitRun.Diagnostics(Update + value + " }");

        await Assert.That(diagnostics).Count().IsEqualTo(1);

        await Assert
            .That(diagnostics[0])
            .StartsWith("ORM150")
            .And.Contains(advised)
            .And.Contains($"'returning one {value}' of a value");
    }

    [Test]
    public async Task Two_members_of_one_name_are_told_the_form_with_a_name()
    {
        var diagnostics = UnitRun.Diagnostics(Update + "{ a.writer.id; a.id } }");

        await Assert
            .That(diagnostics.Single())
            .StartsWith("ORM028")
            .And.Contains("as 'article_id = a.id'");
    }

    [Test]
    public async Task A_binding_holds_a_computed_value()
    {
        var unit =
            "mutation m(id: Uuid) { atomic {\n with w = (update Article a where a.id == id set { a.words = 1 } returning one a.words + 1)\n"
            + " update Article b where b.id == id set { b.words = w }\n } }";

        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
        await Assert.That(UnitRun.CompileErrors(unit)).IsEmpty();
    }

    [Test]
    [Arguments("words", "Int")]
    [Arguments("net", "Decimal")]
    [Arguments("kept", "Int")]
    public async Task A_parameter_named_as_a_member_is_told_to_be_the_parameter(
        string name,
        string type
    )
    {
        foreach (
            var unit in new[]
            {
                $"mutation m(id: Uuid, {name}: {type}) {{ delete Article a where a.id == id returning one {name} }}",
                $"query m({name}: {type}) {{ from a in Article select {name} }}",
            }
        )
        {
            await Assert
                .That(UnitRun.Diagnostics(Extensions + unit).Single())
                .StartsWith($"ORM072 '{name}':")
                .And.Contains($"write 'a.{name}' for the member");
        }
    }

    [Test]
    public async Task A_parameter_named_as_a_member_of_a_source_of_queries_is_told_too()
    {
        var diagnostics = UnitRun.Diagnostics(
            "query m(words: Int) { from e in (from a in Article select { a.words }) select words }"
        );

        await Assert
            .That(diagnostics.Single())
            .StartsWith("ORM072 'words':")
            .And.Contains("write 'e.words' for the member");
    }

    [Test]
    [Arguments("else discard")]
    [Arguments("else update if t.label != label { t.label = label }")]
    public async Task A_computed_value_that_may_be_missing_cannot_tell_a_row_that_existed(
        string otherwise
    )
    {
        var diagnostics = UnitRun.Diagnostics(
            "mutation m(id: Uuid, label: String, article: Article, maybe: Int?) { insert Tag t matched by t.id"
                + $" {{ t.id = id; t.label = label; t.article = article }} {otherwise} returning length(t.label) + maybe }}"
        );

        await Assert
            .That(diagnostics.Single())
            .Contains("'returning' of the value 'length(t.label) + maybe', which may be missing,");
    }

    [Test]
    public async Task A_member_of_a_record_is_taken_in_a_list_as_a_select_takes_it()
    {
        const string record = "record Asked { code: String }\n";

        var query =
            record
            + "query m(id: Uuid, item: Asked) { from a in Article where a.id == id select one { a.id; item.code } }";

        var mutation =
            record
            + "mutation m(id: Uuid, item: Asked) { delete Article a where a.id == id returning one { a.id; item.code } }";

        await Assert.That(UnitRun.Diagnostics(mutation)).IsEquivalentTo(UnitRun.Diagnostics(query));
    }

    // A word of the language on the next line is a name there.
    [Test]
    public async Task A_word_on_the_line_after_a_member_is_no_part_of_it()
    {
        var diagnostics = UnitRun.Diagnostics(Update + "{\n a.id\n like\n } }");

        await Assert.That(diagnostics.Single()).Contains("ORM024 'like':");
    }

    [Test]
    [Arguments("{ a.words }")]
    [Arguments("a.words + 1")]
    [Arguments("{ n = a.words + 1 }")]
    public async Task A_command_after_a_value_is_no_part_of_it(string returning)
    {
        var diagnostics = UnitRun.Diagnostics(
            "mutation m(id: Uuid) { atomic {\n update Article a where a.id == id set { a.words = 1 } returning "
                + returning
                + "\n update Article b where b.id == id set { b.words = 2 } returning b\n } }"
        );

        await Assert
            .That(diagnostics.Where(x => x.StartsWith("ORM001", StringComparison.Ordinal)))
            .IsEmpty();
    }

    [Test]
    public async Task A_member_without_its_alias_is_still_told_to_have_it()
    {
        var diagnostics = UnitRun.Diagnostics(Update + "{ a.id; words } }");

        await Assert.That(diagnostics.Single()).Contains("ORM024 'words':");
        await Assert.That(diagnostics.Single()).Contains("write 'a.words'");
    }

    [Test]
    [Arguments("", "else keep returning { t.id; s = slug(t.label) }")]
    [Arguments("", "else keep returning slug(t.label)")]
    [Arguments(
        "",
        "else update same if t.label != label else keep returning { t.id; s = slug(t.label) }"
    )]
    [Arguments(
        "function wrapped(s: String) { slug(s) }\n",
        "else keep returning { t.id; s = wrapped(t.label) }"
    )]
    [Arguments(
        "extension Tag { folded { slug(this.label) } }\n",
        "else keep returning { t.id; s = t.folded }"
    )]
    public async Task An_impure_database_function_in_plain_else_keep_returning_is_ORM703(
        string extra,
        string tail
    )
    {
        var unit =
            Extensions
            + extra
            + "mutation m(id: Uuid, label: String, article: Article) { insert Tag t matched by t.id { t.id = id; t.label = label; t.article = article } "
            + tail
            + " }";

        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert.That(diagnostics).Count().IsEqualTo(1);

        await Assert
            .That(diagnostics[0])
            .StartsWith("ORM703 ")
            .And.Contains("'else keep' computes 'returning' in two statements")
            .And.EndsWith(
                "; or write '@pure' before 'function slug', if it gives the same for the same arguments"
            );
    }

    [Test]
    [Arguments("else keep returning { t.id; s = pure_slug(t.label) }")]
    [Arguments("else keep returning { t.id; at = now() }")]
    [Arguments(
        "else update { t.label = label } returning { t.id; s = slug(t.label); made = new_id(); at = now() }"
    )]
    [Arguments("else discard returning { t.id; s = slug(t.label); made = new_id(); at = now() }")]
    public async Task Pure_functions_now_and_single_statement_returns_stay_allowed(string tail)
    {
        var unit =
            Extensions
            + "@pure function pure_slug(value: String): String = postgres::\"app.slug\", sqlite::\"slug\"\n"
            + "mutation m(id: Uuid, label: String, article: Article) { insert Tag t matched by t.id { t.id = id; t.label = label; t.article = article } "
            + tail
            + " }";

        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
    }

    [Test]
    public async Task Plain_insert_without_else_and_list_else_keep_allow_impure_functions_in_returning()
    {
        var plain =
            Extensions
            + "mutation m(id: Uuid, label: String, article: Article) { insert Tag t { t.id = id; t.label = label; t.article = article } returning { t.id; s = slug(t.label); made = new_id(); at = now() } }";

        var listKeep =
            Extensions
            + "record NewTag { id: Uuid; label: String; article: Article }\n"
            + "mutation m(items: List<NewTag>) { insert Tag t from i in items matched by t.id { t.id = i.id; t.label = i.label; t.article = i.article } else keep returning { t.id; s = slug(t.label); made = new_id() } }";

        await Assert.That(UnitRun.Diagnostics(plain)).IsEmpty();
        await Assert.That(UnitRun.Diagnostics(listKeep)).IsEmpty();
    }

    [Test]
    public async Task A_result_member_named_old_in_upsert_returning_is_allowed_while_old_row_is_refused()
    {
        var allowed =
            "mutation m(id: Uuid, label: String, article: Article) { insert Tag t matched by t.id { t.id = id; t.label = label; t.article = article } else update { t.label = label } returning { t.id; old = t.label } }";

        var refused =
            "mutation m(id: Uuid, label: String, article: Article) { insert Tag t matched by t.id { t.id = id; t.label = label; t.article = article } else update { t.label = label } returning { old = old.label } }";

        await Assert.That(UnitRun.Diagnostics(allowed)).IsEmpty();
        await Assert.That(UnitRun.Generated(allowed)).Contains("string Old");
        await Assert
            .That(UnitRun.Diagnostics(refused).Single())
            .StartsWith("ORM093")
            .And.Contains("previous row ('old')");
    }

    private static string Record(string unit) =>
        Regex.Match(UnitRun.Generated(unit), @"record (class |struct )?MResult\b[^;]*;").Value;
}
