using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A parameter is written by its name alone, as in a C# lambda or a LINQ query.</summary>
public sealed class ParameterSyntaxTests
{
    [Test]
    public async Task The_generated_parameter_has_the_name_that_is_written()
    {
        var generated = UnitRun.Generated(
            "query by_title(title: String) { from a in Article where a.title == title select a }"
        );

        await Assert.That(generated).Contains("ByTitle(string title, global::");
    }

    [Test]
    public async Task A_declaration_with_the_prefix_states_the_name_without_it()
    {
        var diagnostics = UnitRun.Diagnostics(
            "query q(@title: String) { from a in Article where a.title == title select a }"
        );

        await Assert
            .That(diagnostics)
            .IsEquivalentTo([
                "ORM060 '@title': '@title' is written 'title': a parameter or a 'with' binding is used by its name alone",
            ]);
    }

    [Test]
    [Arguments("query q(title: String) { from a in Article where a.title == @title select a }")]
    [Arguments("query q(title: String) { from a in Article where a.title in @title select a }")]
    [Arguments(
        "query q(title: optional String) { from a in Article where a.title == title when @title select a }"
    )]
    [Arguments("query q(title: Int) { from a in Article order by a.id take @title select a }")]
    [Arguments("mutation m(title: String) { delete Article a where a.title == @title }")]
    [Arguments(
        "mutation m(id: Uuid, title: String) { update Article a where a.id == id set { a.title = @title } }"
    )]
    [Arguments(
        "mutation m(id: Uuid, title: String) { with w = (insert Author x { x.id = id; x.name = title }); insert Tag t { t.id = id; t.label = title; t.article = @title } }"
    )]
    public async Task A_use_with_the_prefix_states_the_name_without_it(string unit)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert
            .That(diagnostics[0])
            .StartsWith("ORM060 '@title': '@title' is written 'title'");
    }

    [Test]
    [Arguments(
        "query q(title: String) { from a in Article where a.title == titel select a }",
        "'titel'",
        "did you mean 'title'?"
    )]
    [Arguments(
        "query q(ids: List<Uuid>) { from a in Article where a.id in idz select a }",
        "'idz'",
        "did you mean 'ids'?"
    )]
    [Arguments(
        "query q(title: optional String) { from a in Article where a.title == title when titel select a }",
        "'titel'",
        "did you mean 'title'?"
    )]
    [Arguments(
        "query q(size: Int) { from a in Article order by a.id take sise select a }",
        "'sise'",
        "did you mean 'size'?"
    )]
    [Arguments(
        "mutation m(key: Uuid, label: String) { insert Tag t { t.id = key; t.article.id = key; t.label = lable } }",
        "'lable'",
        "did you mean 'label'?"
    )]
    [Arguments(
        "mutation m(id: Uuid, name: String) { with writer = (insert Author x { x.id = id; x.name = name }); insert Tag t { t.id = id; t.label = name; t.article = writter } }",
        "'writter'",
        "did you mean 'writer'?"
    )]
    [Arguments(
        "mutation m() { delete Article a where a.title == ghost }",
        "'ghost'",
        "not a parameter or a 'with' binding"
    )]
    public async Task An_unknown_name_is_named_with_the_closest_one_in_scope(
        string unit,
        string at,
        string suggestion
    )
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith($"ORM012 {at}:");
        await Assert.That(diagnostics[0]).Contains(suggestion);
    }

    [Test]
    [Arguments(
        "query q(t: String) { from a in Article where a.title == t && title == t select a }"
    )]
    [Arguments("query q() { from a in Article order by title select a }")]
    [Arguments("query q() { from a in Article select { t = title } }")]
    [Arguments("query q() { from a in Article select { title } }")]
    [Arguments(
        "mutation m(id: Uuid) { update Article a where a.id == id set { a.words = words + 1 } }"
    )]
    [Arguments("mutation m(t: String) { delete Article a where title == t }")]
    [Arguments(
        "mutation m(id: Uuid) { update Article a where a.id == id set { a.words += 1 } returning words }"
    )]
    public async Task A_member_written_alone_shows_its_alias(string unit)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        // A flat projection that fails to parse also reports the brace left behind.
        if (!unit.Contains("select { title }"))
        {
            await Assert.That(diagnostics.Length).IsEqualTo(1);
        }

        await Assert.That(diagnostics[0]).Contains(unit.Contains("words") ? "a.words" : "a.title");
    }

    [Test]
    [Arguments("query q(a: String) { from a in Article select a }", "a", "ORM064")]
    [Arguments("mutation m(a: String) { insert Tag a { a.label = \"x\" } }", "a", "ORM064")]
    [Arguments("mutation m(a: Uuid) { delete Article a where a.id == a }", "a", "ORM064")]
    [Arguments(
        "mutation m(a: Uuid, n: String) { with w = (insert Author a { a.id = a; a.name = n }); delete Tag t where t.id == w }",
        "a",
        "ORM064"
    )]
    [Arguments(
        "mutation m(w: Uuid, n: String) { with w = (insert Author x { x.id = w; x.name = n }); delete Tag t where t.id == w }",
        "w",
        "ORM130"
    )]
    [Arguments(
        "mutation m(id: Uuid, n: String) { with t = (insert Author x { x.id = id; x.name = n }); delete Tag t where t.id == id }",
        "t",
        "ORM064"
    )]
    [Arguments(
        "mutation m(id: Uuid, n: String) { with a = (insert Author x { x.id = id; x.name = n }); with x = (insert Author y { y.id = id; y.name = n }); delete Tag t where t.id == id }",
        "x",
        "ORM064"
    )]
    [Arguments(
        "mutation m(id: Uuid, n: String) { with a = (insert Author a { a.id = id; a.name = n }); delete Tag t where t.id == id }",
        "a",
        "ORM064"
    )]
    [Arguments(
        "mutation m(id: Uuid, n: String) { with w = (insert Author x { x.id = id; x.name = n }); with w = (insert Author y { y.id = id; y.name = n }); delete Tag t where t.id == id }",
        "w",
        "ORM130"
    )]
    public async Task Two_names_of_one_scope_are_refused(string unit, string name, string id)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith($"{id} '{name}':");
        var generated = UnitRun.Generated(unit);

        await Assert.That(generated).DoesNotContain("static partial class AppQueries");
        await Assert.That(generated).DoesNotContain("static partial class AppCommands");
    }

    [Test]
    public async Task Each_bound_command_is_a_scope_of_its_own()
    {
        var diagnostics = UnitRun.Diagnostics(
            "mutation m(id: Uuid, other: Uuid, n: String) { with a = (insert Author x { x.id = id; x.name = n }); with b = (insert Author x { x.id = other; x.name = n }); delete Tag x where x.id == id }"
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("true")]
    [Arguments("false")]
    [Arguments("null")]
    [Arguments("not")]
    public async Task A_word_that_is_a_value_or_an_operator_cannot_be_a_parameter(string word)
    {
        var diagnostics = UnitRun.Diagnostics(
            $"query q({word}: Int) {{ from a in Article select a }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith($"ORM064 '{word}':");
    }

    [Test]
    [Arguments("order")]
    [Arguments("by")]
    [Arguments("from")]
    [Arguments("skip")]
    [Arguments("take")]
    [Arguments("select")]
    [Arguments("where")]
    [Arguments("when")]
    [Arguments("in")]
    [Arguments("is")]
    [Arguments("like")]
    [Arguments("and")]
    [Arguments("or")]
    [Arguments("set")]
    [Arguments("returning")]
    [Arguments("with")]
    [Arguments("insert")]
    [Arguments("update")]
    [Arguments("delete")]
    [Arguments("query")]
    [Arguments("mutation")]
    [Arguments("ascending")]
    [Arguments("descending")]
    [Arguments("optional")]
    [Arguments("std")]
    public async Task A_word_of_the_language_is_usable_as_a_parameter(string word)
    {
        var units = $$"""
            query read({{word}}: Int) {
              from a in Article
              where a.words == {{word}} && a.words in [1] || a.words > {{word}}
              where {{word}} < a.words
              order by a.words + {{word}} descending, a.id
              skip {{word}}
              take {{word}}
              select a
            }

            query optional_read({{word}}: optional Int) {
              from a in Article
              where a.words == {{word}} when {{word}}
              order by a.id
              skip {{word}} when {{word}}
              take {{word}} when {{word}}
              select a
            }

            query composed({{word}}: Int) {
              from a in Article
              where (a.words + {{word}}) > ({{word}}) && a.words == {{word}}
              order by a.id
              select { x = {{word}}; y = a.rating ?? {{word}}; z = {{word}} + 1 }
            }

            mutation write(id: Uuid, {{word}}: Int) {
              update Article a
              where a.id == id && a.words == {{word}}
              set {
                a.words = {{word}}
                a.price = {{word}} + 1
              }
              returning a.words
            }

            mutation add(id: Uuid, {{word}}: Int) {
              with w = (insert Author x { x.id = id; x.name = "n" })
              insert Article a {
                a.id = id
                a.title = "t"
                a.words = {{word}}
                a.price = {{word}} + 0
                a.done = false
                a.created = std::now()
                a.order = {{word}}
                a.writer = w
              }
            }
            """;

        await Assert
            .That(
                UnitRun
                    .Diagnostics(units)
                    .Where(x => !x.StartsWith("ORM067", System.StringComparison.Ordinal))
            )
            .IsEmpty();
    }

    [Test]
    public async Task A_parameter_named_from_in_parentheses_is_the_parameter()
    {
        var diagnostics = UnitRun.Diagnostics(
            "query q(from: Int, in: List<Int>) { from a in Article where a.words == (from) && (from in in) || a.words > 0 select a }"
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    public async Task Parameters_keep_the_declared_order()
    {
        var generated = UnitRun.Generated(
            "query q(b: String, a: Int) { from x in Article where x.words == a && x.title == b select x }"
        );

        await Assert.That(generated).Contains("Q(string b, int a, global::");
    }

    [Test]
    public async Task An_optional_parameter_before_a_required_one_is_refused()
    {
        var diagnostics = UnitRun.Diagnostics(
            "query q(title: optional String, words: Int) { from a in Article where a.words == words select a }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM063 'words':");
    }

    [Test]
    [Arguments("query q(x: Int, x: Int) { from a in Article select a }", "x")]
    public async Task A_name_the_generated_method_cannot_declare_is_refused(string unit, string at)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith($"ORM130 '{at}':");
    }

    [Test]
    public async Task A_mutation_takes_no_optional_parameter()
    {
        var diagnostics = UnitRun.Diagnostics(
            "mutation m(title: optional String) { delete Article a where a.title == title }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM062 'title':");
    }
}
