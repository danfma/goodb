using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The C# spelling of clauses, with compound words apart (016, FR-024 to FR-026).</summary>
public sealed class ClauseSpellingTests
{
    [Test]
    [Arguments("from Article a select a", "from a in Article")]
    [Arguments("from a in Article order by a.words asc select a", "ascending")]
    [Arguments("from a in Article order by a.words desc select a", "descending")]
    [Arguments("from a in Article orderby a.words select a", "order by")]
    [Arguments("from a in Article order by a.words limit 1 select a", "take")]
    [Arguments("from a in Article order by a.words offset 1 select a", "skip")]
    public async Task A_former_spelling_is_refused_with_its_replacement(
        string body,
        string replacement
    )
    {
        var diagnostics = UnitRun.Diagnostics($"query q() {{ {body} }}");

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM020 ");
        await Assert.That(diagnostics[0]).Contains($"'{replacement}");
    }

    // Every place where the parser waits for a clause, or for the end of the unit.
    [Test]
    [Arguments("query q() { orderby from a in Article select a }")]
    [Arguments("query q() { from a in Article orderby a.words select a }")]
    [Arguments("query q() { from a in Article where a.words == 1 orderby a.words select a }")]
    [Arguments(
        "query q(@t: optional String) { from a in Article where a.title == @t when @t orderby a.words select a }"
    )]
    [Arguments("query q() { from a in Article order by a.words take 1 orderby a.words select a }")]
    [Arguments("query q() { from a in Article select a orderby a.words }")]
    [Arguments("query q() { from a in Article select a { title } orderby a.words }")]
    [Arguments("query q() { from a in Article select { a.title } orderby a.words }")]
    [Arguments("mutation m() { orderby delete Article a where a.words == 1 }")]
    [Arguments("mutation m() { delete Article a orderby a.words }")]
    [Arguments("mutation m() { delete Article a where a.words == 1 orderby a.words }")]
    [Arguments(
        "mutation m() { delete Article a where a.words == 1 returning a.title orderby a.words }"
    )]
    [Arguments(
        "mutation m() { update Article a where a.words == 1 orderby a.words set { a.words = 2 } }"
    )]
    [Arguments(
        "mutation m() { update Article a where a.words == 1 set { a.words = 2 } orderby a.words }"
    )]
    [Arguments(
        "mutation m(@title: String) { insert Article a { a.title = @title, a.words = 1 } orderby a.words }"
    )]
    [Arguments(
        "mutation m() { with old_one = (delete Article a where a.words == 1 orderby a.words) delete Article a where a.words == 2 }"
    )]
    public async Task A_joined_clause_word_is_refused_wherever_a_clause_may_start(string unit)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM020 ");
        await Assert.That(diagnostics[0]).Contains("write 'order by'");
    }

    [Test]
    [Arguments("from a in Article orderBy a.words select a", "order by")]
    [Arguments("from a in Article OrderBy a.words select a", "order by")]
    [Arguments("from a in Article orderByDescending a.words select a", "order by … descending")]
    [Arguments("from a in Article order by a.words thenby a.title select a", "order by a, b")]
    [Arguments(
        "from a in Article order by a.words thenByDescending a.title select a",
        "order by a, b descending"
    )]
    [Arguments("from a in Article where a.words notin [1, 2] select a", "not in")]
    [Arguments("from a in Article where a.title isnull select a", "is null")]
    [Arguments("from a in Article where a.title isnot null select a", "is not")]
    [Arguments("from a in Article where a.title isnotnull select a", "is not null")]
    public async Task A_joined_word_is_refused_with_the_words_apart(string body, string spelling)
    {
        var diagnostics = UnitRun.Diagnostics($"query q() {{ {body} }}");

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM020 ");
        await Assert.That(diagnostics[0]).Contains($"write '{spelling}'");
    }

    [Test]
    [Arguments("onconflict (a.id) ignore")]
    [Arguments("onConflict (a.id) ignore")]
    public async Task A_joined_conflict_clause_is_refused_with_the_words_apart(string clause)
    {
        var diagnostics = UnitRun.Diagnostics(
            $"mutation m(@title: String) {{ insert Article a {{ a.title = @title, a.words = 1 }} {clause} }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM020 ");
        await Assert.That(diagnostics[0]).Contains("write 'on conflict'");
    }

    // The operator words are refused by the expression parser, so wherever an expression is written.
    [Test]
    [Arguments("query q() { from a in Article where (a.title isnull) select a }", "is null")]
    [Arguments(
        "query q() { from a in Article where (a.words notin [1]) || a.done select a }",
        "not in"
    )]
    [Arguments(
        "query q() { from a in Article select { x = a.title isnull, y = a.words } }",
        "is null"
    )]
    [Arguments(
        "entity Note { id: Uuid { constraint primary; } body: String?; constraint check (body isnotnull); }",
        "is not null"
    )]
    public async Task A_joined_operator_is_refused_inside_any_expression(
        string declaration,
        string spelling
    )
    {
        var diagnostics = UnitRun.Diagnostics(declaration);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM020 ");
        await Assert.That(diagnostics[0]).Contains($"write '{spelling}'");
    }

    [Test]
    [Arguments("query q() { from isnull in Article where isnull.title == \"\\q\" select isnull }")]
    [Arguments("query q(@title: orderby) { from a in Article select a }")]
    public async Task An_error_about_something_else_keeps_its_message(string unit)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert
            .That(diagnostics.Any(x => x.StartsWith("ORM020 ", System.StringComparison.Ordinal)))
            .IsFalse();

        await Assert.That(diagnostics).IsNotEmpty();
    }

    [Test]
    public async Task A_member_of_a_composition_may_be_named_like_a_joined_word()
    {
        var generated = UnitRun.Generated(
            "query q() { from a in Article select { title = a.title isnull = a.words } }"
        );

        await Assert.That(generated).Contains("Isnull");
    }

    [Test]
    public async Task A_joined_word_is_still_free_to_be_a_name()
    {
        var generated = UnitRun.Generated(
            "query q(@orderby: Int) { from isnull in Article where isnull.words == @orderby select isnull }"
        );

        await Assert.That(generated).Contains("WHERE \"words\" = $1");
    }

    [Test]
    public async Task Order_is_a_clause_only_when_by_follows()
    {
        var generated = UnitRun.Generated(
            "query q(@order: Int) { from order in Article where order.order == @order order by order.order descending select order }"
        );

        await Assert.That(generated).Contains("ORDER BY \"order\" DESC");
    }

    [Test]
    public async Task Repeated_where_clauses_are_all_applied()
    {
        var generated = UnitRun.Generated(
            "query q(@title: String, @words: Int) { from a in Article where a.title == @title where a.words == @words select a }"
        );

        await Assert.That(generated).Contains("WHERE \"title\" = $1 AND \"words\" = $2");
    }

    [Test]
    [Arguments(
        "mutation m(@title: String, @words: Int) { delete Article a where a.title == @title where a.words == @words }",
        "DELETE FROM \"app\".\"article\" WHERE \"title\" = $1 AND \"words\" = $2"
    )]
    [Arguments(
        "mutation m(@title: String, @words: Int) { update Article a where a.title == @title where a.words == @words set { a.order = @words } }",
        "WHERE \"title\" = $2 AND \"words\" = $3"
    )]
    public async Task Repeated_where_clauses_of_a_write_are_all_applied(string unit, string sql)
    {
        await Assert.That(UnitRun.Generated(unit)).Contains(sql);
    }

    [Test]
    public async Task A_parameter_that_is_a_keyword_or_a_local_of_the_method_still_compiles()
    {
        var generated = UnitRun.Generated(
            "query q(@class: String, @session: Int, @statement: Int, @query: Int, @writer: Int) { from a in Article where a.title == @class && a.words == @session && a.words == @statement && a.words == @query && a.words == @writer select a }"
        );

        await Assert
            .That(generated)
            .Contains(
                "Q(string @class, int session, int statement, int query, int writer, global::"
            );

        await Assert.That(generated).Contains("__writer.Write(5, writer);");
        await Assert.That(generated).Contains("__session.Dialect");
    }
}
