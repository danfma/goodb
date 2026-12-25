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
