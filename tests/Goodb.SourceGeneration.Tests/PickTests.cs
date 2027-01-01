using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>pick n per key</c>: what it accepts, and the SQL it becomes (094).</summary>
public sealed class PickTests
{
    [Test]
    public async Task It_numbers_the_rows_of_each_key_and_keeps_the_first_ones()
    {
        var generated = UnitRun.Generated(
            "query q() { from a in Article order by a.title descending pick 1 per a.writer select a }"
        );

        await Assert.That(generated).Contains("row_number() OVER (PARTITION BY ");
        await Assert.That(generated).Contains("__pick0");
        await Assert.That(generated).Contains(" <= 1");
    }

    [Test]
    [Arguments("order by a.title pick 1 per a.writer")]
    [Arguments("order by a.title pick n per a.writer")]
    [Arguments("order by a.title pick 1 per a.writer, a.words")]
    [Arguments("order by a.title pick 1 per a.words + 1")]
    [Arguments("order by a.title pick 2 per a.writer where a.words > 1")]
    [Arguments("order by a.title pick 2 per a.writer skip 1 take 2")]
    [Arguments("order by a.title take 10 pick 2 per a.writer")]
    [Arguments("order by a.title pick 2 per a.writer order by a.words pick 1 per a.words")]
    [Arguments("order by a.title pick 2 per a.writer let w = a.words where w > 1 && w < 9")]
    public async Task It_stands_where_a_page_does(string clauses)
    {
        await Assert.That(Diagnose(clauses)).IsEmpty();
    }

    [Test]
    [Arguments("pick 1 per a.writer", "ORM667")]
    [Arguments("pick 1 per a.writer order by a.title", "ORM667")]
    [Arguments("order by a.title pick 2", "ORM679")]
    [Arguments("order by a.title pick per a.writer", "ORM679")]
    [Arguments("order by a.title take 2 per a.writer", "ORM679")]
    [Arguments("order by a.title skip 2 per a.writer", "ORM679")]
    [Arguments("order by a.title pick n when n per a.writer", "ORM679")]
    [Arguments("order by a.title pick 2 per a.writer when o", "ORM679")]
    [Arguments("order by a.title pick o per a.writer", "ORM679")]
    [Arguments("order by a.title pick 1 per a", "ORM679")]
    [Arguments("order by a.title pick 1 per n", "ORM679")]
    [Arguments("order by a.title pick -1 per a.writer", "ORM068")]
    [Arguments("order by a.title pick t per a.writer", "ORM065")]
    [Arguments("order by a.title pick 1 per a.writer lock a to delete", "ORM491")]
    public async Task What_it_cannot_honor_is_an_error(string clauses, string id)
    {
        var diagnostics = Diagnose(clauses);

        await Assert.That(diagnostics.Select(x => x.Split(' ')[0]).Distinct()).IsEquivalentTo([id]);
    }

    [Test]
    public async Task Without_per_the_error_shows_both_clauses()
    {
        var said = Diagnose("order by a.title pick 2").Single();

        await Assert.That(said).Contains("take 2").And.Contains("pick 2 per …");
    }

    [Test]
    public async Task A_group_after_it_is_told_to_go_before_it()
    {
        var said = Diagnose("order by a.title pick 1 per a.writer group a by a.words into g")
            .First();

        await Assert.That(said).Contains("before 'order by', 'skip', 'take', and 'pick'");
    }

    // As after a page: the rows keep an order that equal rows, being one, cannot have.
    [Test]
    [Arguments("take 3")]
    [Arguments("pick 1 per a.writer")]
    public async Task A_distinct_result_needs_an_order_of_what_it_selects(string chosen)
    {
        var refused = UnitRun.Diagnostics(
            $"query q() {{ from a in Article order by a.title {chosen} select distinct {{ a.words }} }}"
        );

        var ordered = UnitRun.Diagnostics(
            $"query q() {{ from a in Article order by a.title {chosen} order by a.words select distinct {{ a.words }} }}"
        );

        await Assert.That(refused).IsNotEmpty();
        await Assert.That(ordered).IsEmpty();
    }

    [Test]
    public async Task A_take_with_per_shows_the_pick_to_write()
    {
        var said = Diagnose("order by a.title take 2 per a.writer, a.words").Single();

        await Assert.That(said).Contains("pick 2 per a.writer, a.words");
    }

    [Test]
    [Arguments("update Article a where a.words > 1 pick 1 per a.writer set { a.words = 1 }")]
    [Arguments("delete Article a where a.words > 1 pick 1 per a.writer")]
    public async Task A_command_refuses_it(string command)
    {
        await Assert
            .That(UnitRun.DiagnosticIds($"mutation m() {{ {command} }}"))
            .IsEquivalentTo(["ORM650"]);
    }

    [Test]
    public async Task Its_words_stay_free_as_names()
    {
        var unit =
            "query q(per: Int) { from pick in Article where pick.words > per "
            + "order by pick.title pick per per pick.writer select pick }";

        await Assert.That(UnitRun.DiagnosticIds(unit)).IsEmpty();
    }

    private static string[] Diagnose(string clauses) =>
        UnitRun.Diagnostics(
            $"query q(n: Int, t: String, o: Int? = null) {{ from a in Article {clauses} select a }}"
        );
}
