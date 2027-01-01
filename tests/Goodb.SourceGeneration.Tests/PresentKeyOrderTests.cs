using System;
using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// #441: PostgreSQL is told where a missing value goes only where the conditions of the rows leave one. The clause keeps
/// an index in the usual order from being used.
/// </summary>
public sealed class PresentKeyOrderTests
{
    private const string Placed = "\"rating\" DESC NULLS LAST";

    private static readonly string[] MayBeOptional = ["least: Double", "n: Int"];

    private static readonly string[] Parameters =
    [
        .. MayBeOptional,
        "text: String",
        "editor: Uuid",
        "ratings: List<Double>",
        "bound: Double?",
    ];

    [Test]
    [Arguments("where a.rating == least")]
    [Arguments("where a.rating < least")]
    [Arguments("where a.rating <= least")]
    [Arguments("where a.rating > least")]
    [Arguments("where a.rating >= least")]
    [Arguments("where least <= a.rating")]
    [Arguments("where a.rating != least")]
    [Arguments("where least != a.rating")]
    [Arguments("where a.rating != a.words")]
    [Arguments("where a.rating in ratings")]
    [Arguments("where a.rating in [1.0, 2.0]")]
    [Arguments("where a.rating is not null")]
    [Arguments("where a.words == n && a.rating >= least && a.done")]
    [Arguments("where a.words == n && (a.done && (a.rating >= least))")]
    [Arguments("where a.words == n where a.rating >= least")]
    [Arguments("where a.words == n when n where a.rating >= least")]
    [Arguments("where a.rating >= a.words")]
    [Arguments("where a.rating < least || a.done where a.rating is not null")]
    [Arguments("where bound is not null && a.rating >= bound")]
    public async Task A_condition_that_every_row_has_to_pass_leaves_the_clause_out(string where)
    {
        var generated = Generated(
            $"from a in Article {where} order by a.rating descending select {{ a.id }}"
        );

        await Assert.That(generated).Contains("\"rating\" DESC").And.DoesNotContain("NULLS");
    }

    [Test]
    [Arguments("")]
    [Arguments("where a.words == n")]
    [Arguments("where a.rating is null")]
    [Arguments("where a.rating not in ratings")]
    [Arguments("where a.rating not in [1.0, 2.0]")]
    [Arguments("where !(a.rating in ratings)")]
    [Arguments("where !(a.rating == least)")]
    [Arguments("where a.rating != least || a.done")]
    [Arguments("where a.rating in ratings || a.done")]
    [Arguments("where a.rating != least when least")]
    [Arguments("where a.rating >= least || a.done")]
    [Arguments("where a.words == n && (a.rating >= least || a.done)")]
    [Arguments("where a.rating >= least || a.rating is null")]
    [Arguments("where bound is null || a.rating >= bound")]
    [Arguments("where a.rating >= least or where a.words == n when n")]
    [Arguments("where !(a.rating >= least)")]
    [Arguments("where !(a.rating is not null && a.done)")]
    [Arguments("where a.rating >= least when least")]
    [Arguments("where a.words == n where a.rating >= least when least")]
    [Arguments("where (a.rating ?? 1.0) >= least")]
    [Arguments("where a.rating + 1.0 >= least")]
    [Arguments("where a.editor.nick is not null")]
    [Arguments("where any(from b in Article where b.rating >= least && b.id == a.id)")]
    public async Task Any_other_condition_keeps_it(string where)
    {
        var generated = Generated(
            $"from a in Article {where} order by a.rating descending select {{ a.id }}"
        );

        await Assert.That(generated).Contains(Placed);
    }

    [Test]
    public async Task The_condition_of_a_left_join_says_nothing_of_the_row_that_it_joins()
    {
        const string joined =
            "from a in Article left join b in Article on b.words == a.words && b.rating >= least";

        var without = Generated($"{joined} order by b?.rating descending select {{ a.id }}");

        var filtered = Generated(
            $"{joined} where b?.rating is not null order by b?.rating descending select {{ a.id }}"
        );

        await Assert.That(without).Contains(Placed);
        await Assert.That(filtered).DoesNotContain("NULLS");
    }

    // No row without the value passes it, but it is no condition of the 'where'.
    [Test]
    public async Task The_condition_of_a_join_is_not_judged()
    {
        const string joined =
            "from a in Article join b in Article on b.words == a.words && b.rating >= least";

        var without = Generated($"{joined} order by b.rating descending select {{ a.id }}");

        var filtered = Generated(
            $"{joined} where b.rating is not null order by b.rating descending select {{ a.id }}"
        );

        await Assert.That(without).Contains(Placed);
        await Assert.That(filtered).DoesNotContain("NULLS");
    }

    // A whole number is compared with a wider one as it is, and is converted for a Decimal.
    [Test]
    [Arguments("b?.words != n", false)]
    [Arguments("b?.words as Long > n", false)]
    [Arguments("b?.words > a.price", true)]
    public async Task A_whole_number_is_judged_where_the_comparison_does_not_convert_it(
        string where,
        bool keeps
    )
    {
        var generated = Generated(
            $"from a in Article left join b in Article on b.writer.id == a.writer.id where {where} order by b?.words descending select {{ a.id }}"
        );

        await Assert.That(generated).Contains("\"words\" DESC");
        await Assert.That(generated.Contains("NULLS", StringComparison.Ordinal)).IsEqualTo(keeps);
    }

    [Test]
    public async Task A_pattern_is_not_judged()
    {
        var generated = Generated(
            "from a in Article where a.editor.nick like \"a%\" order by a.editor.nick select { a.id }"
        );

        await Assert.That(generated).Contains("\"nick\" ASC NULLS FIRST");
    }

    // The same column of another row of the same table.
    [Test]
    public async Task The_condition_of_one_row_says_nothing_of_another()
    {
        var generated = Generated(
            "from a in Article join b in Article on b.words == a.words where b.rating >= least order by a.rating descending, b.rating select { a.id }"
        );

        await Assert
            .That(generated)
            .Contains("\"a\".\"rating\" DESC NULLS LAST, \"b\".\"rating\" ASC");
        await Assert.That(generated).DoesNotContain("\"b\".\"rating\" ASC NULLS");
    }

    [Test]
    public async Task A_member_behind_a_reference_is_that_of_the_same_path()
    {
        var same = Generated(
            "from a in Article where a.editor.nick >= text order by a.editor.nick select { a.id }"
        );

        var other = Generated(
            "from a in Article where a.writer.nick >= text order by a.editor.nick select { a.id }"
        );

        var key = Generated(
            "from a in Article where a.editor.id == editor order by a.editor.id select { a.id }"
        );

        var otherKey = Generated(
            "from a in Article where a.editor.id != editor order by a.editor.id select { a.id }"
        );

        await Assert.That(same).Contains("\"nick\" ASC").And.DoesNotContain("NULLS");
        await Assert.That(other).Contains("\"nick\" ASC NULLS FIRST");
        await Assert.That(key).DoesNotContain("NULLS");
        await Assert.That(otherKey).Contains("<>").And.DoesNotContain("NULLS");
    }

    [Test]
    public async Task An_expression_that_is_a_key_keeps_it()
    {
        var generated = Generated(
            "from a in Article where a.rating >= least order by a.rating + 1.0 descending, (a.rating) select { a.id }"
        );

        await Assert.That(generated).Contains("DESC NULLS LAST, \"rating\" ASC");
        await Assert.That(generated).DoesNotContain("NULLS FIRST");
    }

    // The same expression in both, whatever parentheses are around it; and a query may give another value each time.
    [Test]
    [Arguments("length(a.editor.nick)", "length(a.editor.nick) is not null", false)]
    [Arguments("a.rating + 1.0", "(a.rating) + 1.0 >= least", false)]
    [Arguments("a.rating + 1.0", "a.rating + 2.0 >= least", true)]
    [Arguments("length(a.editor.nick)", "length(a.writer.nick) is not null", true)]
    [Arguments("length(a.editor.nick)", "length(a.editor.nick) > n || a.done", true)]
    [Arguments(
        "max(from t in a.tags select t.label)",
        "max(from t in a.tags select t.label) is not null",
        true
    )]
    public async Task An_expression_is_there_where_a_condition_is_about_the_same_one(
        string key,
        string where,
        bool keeps
    )
    {
        var generated = Generated(
            $"from a in Article where {where} order by {key} descending select {{ a.id }}"
        );

        await Assert.That(generated.Contains("NULLS", StringComparison.Ordinal)).IsEqualTo(keeps);
    }

    // The order is written twice: in the block that numbers the rows, or takes the page, and around it.
    [Test]
    [Arguments("where a.rating >= least order by a.rating descending pick 1 per a.writer", 0, 2)]
    [Arguments("order by a.rating descending pick 1 per a.writer", 2, 2)]
    [Arguments("order by a.rating descending pick 1 per a.writer where a.rating >= least", 2, 2)]
    [Arguments("where a.rating >= least order by a.rating descending take 4", 0, 2)]
    [Arguments("order by a.rating descending take 4", 2, 2)]
    public async Task Both_places_of_an_order_say_the_same(string clauses, int placed, int orders)
    {
        var generated = Generated($"from a in Article {clauses} select a {{ id; tags: {{ id }} }}");

        await Assert.That(Count(generated, "\"rating\" DESC")).IsEqualTo(orders);
        await Assert.That(Count(generated, Placed)).IsEqualTo(placed);
    }

    [Test]
    [Arguments("take 9")]
    [Arguments("pick 1 per a.writer")]
    public async Task What_held_before_a_page_holds_for_a_key_of_after_it_only_where_it_is_written_again(
        string bound
    )
    {
        var page = $"from a in Article where a.rating >= least order by a.words {bound}";

        var unsaid = Generated($"{page} order by a.rating descending select {{ a.id }}");

        var said = Generated(
            $"{page} where a.rating >= least order by a.rating descending select {{ a.id }}"
        );

        await Assert.That(unsaid).Contains(Placed);
        await Assert.That(said).DoesNotContain("NULLS");
    }

    [Test]
    [Arguments("where a.rating >= least group a by a.rating into g", "", false)]
    [Arguments("group a by a.rating into g", "where g.rating >= least", false)]
    [Arguments("group a by a.rating into g", "", true)]
    [Arguments("group a by a.rating into g", "where count(g) > n", true)]
    public async Task The_key_of_a_group_is_judged_by_the_conditions_of_before_and_after_it(
        string before,
        string after,
        bool keeps
    )
    {
        var generated = Generated(
            $"from a in Article {before} {after} order by g.rating descending select {{ g.rating; n = count(g) }}"
        );

        await Assert.That(generated).Contains("\"rating\" DESC");
        await Assert.That(generated.Contains("NULLS", StringComparison.Ordinal)).IsEqualTo(keeps);
    }

    [Test]
    public async Task A_query_in_parentheses_and_a_collection_are_judged_by_their_own_conditions()
    {
        var generated = Generated(
            """
            from w in Author
            select {
              w.id
              best = (from a in Article where a.writer.id == w.id && a.rating >= least order by a.rating descending take 2 select { a.id })
              first = (from a in Article where a.writer.id == w.id order by a.rating take 1 select one a.title)
            }
            """
        );

        await Assert.That(generated).Contains("\"rating\" DESC").And.DoesNotContain("NULLS LAST");
        await Assert.That(generated).Contains("\"rating\" ASC NULLS FIRST");
    }

    [Test]
    [Arguments("a.words == n && a.rating >= least", false)]
    [Arguments("a.words == n", true)]
    [Arguments("a.rating >= least || a.done", true)]
    [Arguments("a.writer.nick == text && a.rating >= least", false)]
    [Arguments("a.rating >= length(a.title)", false)]
    // What goes through a reference is read in a query of its own.
    [Arguments("a.rating >= length(a.writer.name)", true)]
    public async Task The_rows_that_an_update_chooses_are_judged_by_its_where(
        string where,
        bool keeps
    )
    {
        var generated = PostgreSql(
            $$"""
            mutation m(n: Int, least: Double, text: String) {
              update Article a
              where {{where}}
              order by a.rating descending
              take 2
              set { a.done = true }
            }
            """
        );

        await Assert.That(generated).Contains("\"rating\" DESC");
        await Assert.That(generated.Contains("NULLS", StringComparison.Ordinal)).IsEqualTo(keeps);
    }

    private static string Generated(string query)
    {
        var optional = MayBeOptional
            .Where(x => query.Contains($"when {x.Split(':')[0]}", StringComparison.Ordinal))
            .ToList();

        var parameters = Parameters.Except(optional).Concat(optional.Select(x => $"{x}? = null"));

        return PostgreSql($"query q({string.Join(", ", parameters)}) {{\n{query}\n}}");
    }

    // A statement that is put together as it runs is in escaped texts.
    private static string PostgreSql(string unit)
    {
        var run = UnitRun.Of(unit);
        var errors = string.Join('\n', run.Diagnostics);

        return errors.Length > 0
            ? throw new InvalidOperationException(errors)
            : string.Join(
                '\n',
                run.GeneratedTrees.Where(x =>
                        x.FilePath.Contains("PostgreSql", StringComparison.Ordinal)
                    )
                    .Select(x => x.ToString().Replace("\\\"", "\"", StringComparison.Ordinal))
            );
    }

    private static int Count(string text, string part) => text.Split(part).Length - 1;
}
