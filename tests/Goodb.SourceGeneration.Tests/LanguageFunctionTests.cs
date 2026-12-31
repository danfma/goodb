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

    // Whatever a method was, the function that takes its place is the same SQL.
    [Test]
    [Arguments("upper(a.title) == words", "a.title.ToUpper() == words")]
    [Arguments("lower(trim(a.title)) == words", "a.title.Trim().ToLower() == words")]
    [Arguments("length(a.editor.nick) > 1", "a.editor.nick.Length > 1")]
    [Arguments("contains(a.title, words)", "a.title.Contains(words)")]
    [Arguments("!starts_with(a.title, words)", "!a.title.StartsWith(words)")]
    [Arguments("ends_with(a.title, words)", "a.title.EndsWith(words)")]
    [Arguments("a.created < now()", "a.created < std::now()")]
    [Arguments("a.created < std.now()", "a.created < std::now()")]
    public async Task It_is_the_sql_of_what_it_replaces(string predicate, string replaced)
    {
        var statements = Statements(predicate);

        await Assert.That(statements).Contains("SELECT");
        await Assert.That(statements).IsEqualTo(Statements(replaced));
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
