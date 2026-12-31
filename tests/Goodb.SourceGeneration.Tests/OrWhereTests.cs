using System.Text.RegularExpressions;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>or where</c>: filters of which one is enough, each with a <c>when</c> of its own (102).</summary>
public sealed class OrWhereTests
{
    private const string Parameters =
        "p: String? = null, q: String? = null, n: Int? = null, always: String = \"x\"";

    [Test]
    [Arguments("where a.title == p when p or where a.words == n when n")]
    [Arguments(
        "where a.title == p when p or where a.words == n when n or where a.title == q when q"
    )]
    [Arguments("where a.title == always or where a.words == n when n")]
    [Arguments("where a.words == n when n or where a.title == always")]
    [Arguments("where a.title == always or where a.words == 1 or where a.words == n when n")]
    [Arguments(
        "where a.words > 0 where a.title == p when p or where a.words == n when n where a.words < 9"
    )]
    [Arguments("where a.title == p || a.words == 1 when p or where a.words == n when n")]
    [Arguments(
        "where any(from t in a.tags where t.label == p when p or where t.label == q when q)"
    )]
    [Arguments(
        "where count(from t in a.tags where t.label == p when p or where t.label == q when q) > 1 when n"
    )]
    [Arguments("group a by a.title into g where count(g) > n when n or where g.title == p when p")]
    [Arguments(
        "group a by a.title into g where any(from x in g where x.words > n when n or where x.words == 1)"
    )]
    public async Task One_of_several_filters_is_enough(string body)
    {
        var select = body.StartsWith("group", StringComparison.Ordinal)
            ? "{ g.title; n = 1 }"
            : "a";
        var unit = $"query q({Parameters}) {{ from a in Article {body} select {select} }}";

        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
        await Assert.That(UnitRun.CompileErrors(unit)).IsEmpty();
        await Assert.That(UnitRun.Generated(unit)).Contains("\" OR \"").Or.Contains(" OR ");
    }

    [Test]
    public async Task The_word_is_a_name_everywhere_else()
    {
        const string unit =
            "query q(or: String? = null, n: Int? = null) { from a in Article where a.title == or when or or where a.words == n when n select { or = a.title } }";

        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
        await Assert.That(UnitRun.CompileErrors(unit)).IsEmpty();
    }

    [Test]
    [Arguments(
        "where a.title == always or where a.words == 1",
        "a.title == always || a.words == 1"
    )]
    [Arguments(
        "where a.title == p when p where a.words == 1 or where a.words == 2 or where a.words == 3",
        "a.words == 1 || a.words == 2 || a.words == 3"
    )]
    [Arguments(
        "where a.words > 1 ? a.words < 9 : a.words == 0 or where a.title == always",
        "(a.words > 1 ? a.words < 9 : a.words == 0) || a.title == always"
    )]
    [Arguments(
        "where (a.writer.id == a.editor.id) ?? a.done or where a.words == 1",
        "((a.writer.id == a.editor.id) ?? a.done) || a.words == 1"
    )]
    [Arguments(
        "where a.words == 1 or where (a.writer.id == a.editor.id) ?? a.done",
        "a.words == 1 || ((a.writer.id == a.editor.id) ?? a.done)"
    )]
    public async Task Filters_that_are_all_always_there_are_written_as_one(
        string where,
        string written
    )
    {
        var told = Told(where);

        await Assert.That(told).HasSingleItem();
        await Assert.That(told[0]).StartsWith("ORM698").And.Contains($"'where {written}'");
    }

    [Test]
    [Arguments("or where a.title == p when p")]
    [Arguments("where a.title == p when p order by a.id or where a.words == n when n")]
    [Arguments("where a.title == p when p let w = a.words or where a.words == n when n")]
    [Arguments("where a.title == p when p take 3 or where a.words == n when n")]
    public async Task It_follows_a_filter(string body)
    {
        var told = Told(body);

        await Assert.That(told).HasSingleItem();
        await Assert.That(told[0]).StartsWith("ORM001").And.Contains("right after the 'where'");
    }

    [Test]
    [Arguments(
        "update Article a where a.id == id or where a.words == 1 set { a.words = 2 }",
        "update"
    )]
    [Arguments("delete Article a where a.id == id or where a.words == 1", "delete")]
    public async Task A_mutation_leaves_no_filter_out(string command, string word)
    {
        var told = UnitRun.Diagnostics($"mutation m(id: Int) {{ {command} }}");

        await Assert.That(told).HasSingleItem();
        await Assert
            .That(told[0])
            .StartsWith("ORM001")
            .And.Contains($"no filter of '{word}' is left out")
            .And.Contains("'||'");
    }

    [Test]
    public async Task There_is_no_other_word_before_where()
    {
        await Assert
            .That(Told("where a.title == p when p and where a.words == n when n"))
            .IsNotEmpty();
        await Assert
            .That(Told("where a.title == p when p not where a.words == n when n"))
            .IsNotEmpty();
    }

    [Test]
    public async Task Each_filter_is_asked_for_its_own_parameters()
    {
        var told = Told("where a.title == p when p or where a.words == n");

        await Assert.That(told).HasSingleItem();

        await Assert
            .That(told[0])
            .StartsWith("ORM061 'n'")
            .And.Contains("'or where a.words == n when n'");
    }

    [Test]
    public async Task Each_filter_is_about_the_row()
    {
        var told = Told("where a.title == p when p or where always == \"x\"");

        await Assert.That(told).HasSingleItem();
        await Assert.That(told[0]).Contains("always == \"x\"");
    }

    private static string[] Told(string body) =>
        UnitRun.Diagnostics($"query q({Parameters}) {{ from a in Article {body} select a }}");
}
