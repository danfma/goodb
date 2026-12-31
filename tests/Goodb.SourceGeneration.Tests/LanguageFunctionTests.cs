using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The functions of the language (105), which are called by their name alone or after <c>std.</c>.</summary>
public sealed class LanguageFunctionTests
{
    [Test]
    [Arguments("upper(a.title) == words", "upper(")]
    [Arguments("lower(a.title) == words", "lower(")]
    [Arguments("trim(a.title) == words", "btrim(")]
    [Arguments("starts_with(a.title, words)", "starts_with(")]
    [Arguments("ends_with(a.title, words)", "reverse(")]
    [Arguments("contains(a.title, words)", "strpos(")]
    [Arguments("length(a.title) > 1", "length(")]
    [Arguments("std.length(a.title) > 1", "length(")]
    [Arguments("std.contains(std.trim(a.title), words)", "strpos(btrim(")]
    public async Task A_function_writes_its_sql(string predicate, string sql)
    {
        var unit = Unit(predicate);

        var errors = UnitRun
            .Diagnostics(unit)
            .Where(x => !x.StartsWith("ORM066", StringComparison.Ordinal))
            .ToList();

        await Assert.That(errors).IsEmpty();
        await Assert.That(UnitRun.Generated(unit)).Contains(sql);
    }

    [Test]
    [Arguments("lower")]
    [Arguments("upper")]
    public async Task Changing_case_warns_about_sqlite(string function)
    {
        var diagnostics = UnitRun.Diagnostics(Unit($"{function}(a.title) == words"));

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM066 ");
        await Assert.That(diagnostics[0]).Contains($"'{function}'");
    }

    [Test]
    [Arguments("contains(a.title)", "two arguments")]
    [Arguments("trim(a.title, words) == words", "one argument")]
    [Arguments("contains(a.title, 1)", "not a value of type String")]
    [Arguments("upper(a.words) == words", "String")]
    [Arguments("length(a.words) == 1", "String or a Bytes")]
    public async Task A_wrong_argument_is_refused_once(string predicate, string message)
    {
        var diagnostics = UnitRun.Diagnostics(Unit(predicate));

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM065 ");
        await Assert.That(diagnostics[0]).Contains(message);
    }

    [Test]
    public async Task The_function_of_the_module_comes_before_that_of_the_language()
    {
        const string declared = "function lower(value: String): String = \"own_lower\"\n\n";

        var own = Statements("lower(a.title) == words", declared);
        var ofLanguage = Statements("std.lower(a.title) == words", declared);

        await Assert.That(own).Contains("own_lower");
        await Assert.That(ofLanguage).DoesNotContain("own_lower");
        await Assert.That(ofLanguage).Contains("WHERE lower(");
    }

    // The SQL of a view is in the history of a database, where a converted text is compared with it.
    [Test]
    public async Task The_length_of_a_member_leaves_the_name_of_the_row_in_the_sql()
    {
        const string own = "function length(value: String): Int = \"own_length\"\n\n";

        await Assert.That(Statements("length(a.title) > 1")).Contains("length(\"a\".\"title\") > ");
        await Assert
            .That(Statements("std.length(a.title) > 1", own))
            .Contains("length(\"a\".\"title\") > ");
        await Assert
            .That(Statements("length(a.title) > 1", own))
            .Contains("own_length\"(\"title\") > ");
        await Assert.That(Statements("upper(a.title) == words")).Contains("upper(\"title\") = ");
    }

    [Test]
    public async Task The_parentheses_that_in_asks_for_are_not_in_the_sql()
    {
        const string schema = """
            module app
            entity Product { id: Long @primary; nick: String?; tags: Set<String> }
            """;

        var written = Filled.Generated(
            schema,
            "query q(word: String) { from p in Product where (p.nick ?? word) in p.tags select p }"
        );

        await Assert.That(written).Contains("ARRAY[CAST(COALESCE(\"nick\"");
        await Assert.That(written).Contains("goodb_contains(\"tags\", COALESCE(\"nick\"");
    }

    // What a comparison writes without parentheses of its own keeps those around it: '=' binds more than 'AND'.
    [Test]
    [Arguments("(p.pages > 1 && p.pages < 9)", " = (\"p\".\"pages\" > ")]
    [Arguments("(!(p.pages > 1))", " = (NOT (")]
    [Arguments("(p.nick is null)", " = (\"p\".\"nick\" IS NULL)")]
    [Arguments("(p.done ?? true)", " = COALESCE(")]
    [Arguments("(p.pages > 1 ? true : false)", " = CASE ")]
    public async Task What_is_sought_in_a_table_is_one_value(string sought, string sql)
    {
        const string schema = """
            module app
            entity Product {
              id: Long @primary; pages: Int; done: Bool?; nick: String?
              flags: Set<Bool>(table: "product_flags")
            }
            """;

        var written = Filled.Generated(
            schema,
            $"query q() {{ from p in Product where {sought} in p.flags select p {{ id }} }}"
        );

        await Assert.That(written).Contains(sql);
    }

    [Test]
    [Arguments("length(i.name) is null")]
    [Arguments("length(p.main.name) is null")]
    [Arguments("length(p.titles[\"en\"]?.name) is not null")]
    public async Task The_length_of_what_may_be_missing_is_tested_for_null(string condition)
    {
        const string schema = """
            module app
            entity Item { id: Long @primary; name: String?; product: Product }
            entity Title { product: Product; code: String; name: String?; rules { primary(product, code) } }
            entity Product {
              id: Long @primary
              main: Item?
              items: Set<Item>
              titles: Map<String, Title>(key: code)
            }
            """;

        var where = condition.Contains("i.")
            ? $"any(from i in p.items where {condition})"
            : condition;

        var diagnostics = Filled.Diagnostics(
            schema,
            $"query q() {{ from p in Product where {where} select p {{ id }} }}"
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("std.today() > a.created", "'std.today' does not exist")]
    [Arguments("has_key(a.title, words)", "asks a Map, not a String")]
    public async Task A_call_that_means_nothing_is_refused(string predicate, string message)
    {
        var diagnostics = UnitRun.Diagnostics(Unit(predicate));

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM065 ");
        await Assert.That(diagnostics[0]).Contains(message);
    }

    [Test]
    [Arguments("a.title.ToUpper() == words", "upper(a.title)")]
    [Arguments("a.title.ToLower() == words", "lower(a.title)")]
    [Arguments("a.title.Trim() == words", "trim(a.title)")]
    [Arguments("a.title.StartsWith(words)", "starts_with(a.title, words)")]
    [Arguments("a.title.EndsWith(words)", "ends_with(a.title, words)")]
    [Arguments("a.title.Contains(words)", "contains(a.title, words)")]
    [Arguments("a.title.Contains(a.writer.name)", "contains(a.title, a.writer.name)")]
    [Arguments("a.title.Length > 1", "length(a.title)")]
    [Arguments("(a.title + words).Trim() == words", "trim((a.title + words))")]
    [Arguments("a.created < std::now()", "now()")]
    public async Task An_old_form_is_refused_once_with_the_new_text(string predicate, string text)
    {
        var diagnostics = UnitRun.Diagnostics(Unit(predicate));

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM105 ");
        await Assert.That(diagnostics[0]).Contains($"write '{text}'");
    }

    // Each is written as now within the text of the one around it.
    [Test]
    [Arguments("a.title.Trim().Length > 1", "trim(a.title)|length(trim(a.title))")]
    [Arguments("a.title.Trim().ToUpper() == words", "trim(a.title)|upper(trim(a.title))")]
    [Arguments(
        "a.title.StartsWith(words.ToLower())",
        "lower(words)|starts_with(a.title, lower(words))"
    )]
    [Arguments("a.title.Contains(words.Trim())", "trim(words)|contains(a.title, trim(words))")]
    [Arguments(
        "a.title.Length > 1 && a.title.ToUpper() == words",
        "upper(a.title)|length(a.title)"
    )]
    public async Task Each_old_form_is_told_with_its_own_new_text(string predicate, string texts)
    {
        var diagnostics = UnitRun.Diagnostics(Unit(predicate));

        await Assert
            .That(diagnostics.Select(x => x.Split("write '")[1].TrimEnd('\'')))
            .IsEquivalentTo(texts.Split('|'));
        await Assert
            .That(diagnostics.All(x => x.StartsWith("ORM105 ", StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    [Arguments("lower", "a.title.ToLower() == words", "std.lower(a.title)")]
    [Arguments("contains", "a.title.Contains(words)", "std.contains(a.title, words)")]
    [Arguments("length", "a.title.Length == 1", "std.length(a.title)")]
    public async Task The_new_text_names_the_library_where_the_module_has_the_name(
        string function,
        string predicate,
        string text
    )
    {
        var diagnostics = UnitRun.Diagnostics(
            $"function {function}(value: String): String = \"f\"\n\n" + Unit(predicate)
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).Contains($"write '{text}'");
    }

    [Test]
    [Arguments("p.tags.Contains(word)", "word in p.tags")]
    [Arguments("!p.tags.Contains(word)", "word not in p.tags")]
    [Arguments("p.tags.Contains(p.nick ?? word)", "(p.nick ?? word) in p.tags")]
    [Arguments("p.titles.ContainsKey(word)", "has_key(p.titles, word)")]
    public async Task A_search_of_a_collection_is_told_with_in(string predicate, string text)
    {
        const string schema = """
            module app
            entity Product {
              id: Long @primary
              nick: String?
              tags: Set<String>
              titles: Map<String, String>
            }
            """;

        var diagnostics = Filled.Diagnostics(
            schema,
            $"query q(word: String) {{ from p in Product where {predicate} select p }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).Contains("ORM105");
        await Assert.That(diagnostics[0]).Contains($"write '{text}'");
    }

    [Test]
    [Arguments("", "p.owner == session::owner_id", "ORM105", "write 'session.owner_id'")]
    [Arguments("", "p.owner == session.owner_id", "", "")]
    [Arguments("", "p.owner == session.nobody", "ORM", "session.nobody")]
    public async Task A_value_of_the_session_is_read_after_a_point(
        string declared,
        string predicate,
        string id,
        string message
    )
    {
        const string schema = """
            module app
            session owner_id: Int
            entity Product { id: Long @primary; owner: Int }
            """;

        var diagnostics = Filled.Diagnostics(
            schema + declared,
            $"query q() {{ from p in Product where {predicate} select p }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(id.Length == 0 ? 0 : 1);
        await Assert.That(string.Concat(diagnostics)).Contains(id);
        await Assert.That(string.Concat(diagnostics)).Contains(message);
    }

    [Test]
    [Arguments("a.title = trim(name)", "")]
    [Arguments("a.words = length(name)", "")]
    [Arguments("a.created = now()", "")]
    [Arguments("a.words = trim(name)", "String")]
    [Arguments("a.words = contains(name, \"a\")", "Bool")]
    public async Task What_it_gives_is_assigned_to_a_member_of_its_type(
        string assignment,
        string refused
    )
    {
        var diagnostics = UnitRun.Diagnostics(
            $"mutation m(name: String) {{ update Article a where a.words == 1 set {{ {assignment} }} }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(refused.Length == 0 ? 0 : 1);
        await Assert.That(string.Concat(diagnostics)).Contains(refused);
        await Assert.That(string.Concat(diagnostics)).DoesNotContain("now()");
    }

    // The statements alone: the snapshot of the schema holds the text of the file.
    private static string Statements(string predicate, string declared = "") =>
        string.Join(
            '\n',
            UnitRun
                .Of(declared + Unit(predicate))
                .GeneratedTrees.Where(x =>
                    x.FilePath.EndsWith("PostgreSql.g.cs", StringComparison.Ordinal)
                    || x.FilePath.EndsWith("Sqlite.g.cs", StringComparison.Ordinal)
                )
                .Select(x => x.ToString())
        );

    private static string Unit(string predicate) =>
        $"query q(words: String) {{ from a in Article where {predicate} select a }}";
}
