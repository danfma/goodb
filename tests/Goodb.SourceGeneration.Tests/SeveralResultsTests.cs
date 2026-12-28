using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Queries without <c>from</c> returning several results or one value in a single row (056).</summary>
public sealed class SeveralResultsTests
{
    [Test]
    public async Task A_page_with_total_and_any_emits_a_ValueTask_record_and_one_statement()
    {
        var result = UnitRun.Of(
            """
            query articles_page(writer: Uuid, offset: Int) {
              select {
                items = (
                  from a in Article
                  where a.writer.id == writer
                  order by a.created descending
                  skip offset
                  take 20
                  select a { id, price }
                ),
                total = (from a in Article where a.writer.id == writer select a).Count(),
                has_done = (from a in Article where a.writer.id == writer && a.done select a).Any()
              }
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        var generated = string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()));

        await Assert
            .That(generated)
            .Contains(
                "public async global::System.Threading.Tasks.ValueTask<ArticlesPageResult> ArticlesPage("
            );

        await Assert
            .That(generated)
            .Contains(
                "public sealed partial record ArticlesPageResult(global::System.Collections.Generic.IReadOnlyList<ArticlesPageResultItems> Items, int Total, bool HasDone);"
            );

        await Assert
            .That(generated)
            .Contains(
                "public sealed partial record ArticlesPageResultItems(global::System.Guid Id, decimal Price);"
            );

        await Assert
            .That(generated)
            .Contains(
                "global::System.ArgumentOutOfRangeException.ThrowIfNegative(offset, \"offset\");"
            );

        await Assert.That(generated).Contains("FROM (SELECT 1) AS \"__one\" CROSS JOIN LATERAL");
    }

    [Test]
    public async Task A_single_aggregate_without_from_emits_a_ValueTask_of_its_type()
    {
        var result = UnitRun.Of(
            """
            query article_count(writer: Uuid) {
              select (from a in Article where a.writer.id == writer select a).Count()
            }

            query max_price(writer: Uuid) {
              select (from a in Article where a.writer.id == writer select a.price).Max()
            }

            query sum_price(writer: Uuid) {
              select (from a in Article where a.writer.id == writer select a.price).Sum()
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        var generated = string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()));

        await Assert
            .That(generated)
            .Contains("public async global::System.Threading.Tasks.ValueTask<int> ArticleCount(");

        await Assert
            .That(generated)
            .Contains("public async global::System.Threading.Tasks.ValueTask<decimal?> MaxPrice(");

        await Assert
            .That(generated)
            .Contains("public async global::System.Threading.Tasks.ValueTask<decimal> SumPrice(");

        await Assert.That(generated).DoesNotContain("ArticleCountResult");
    }

    [Test]
    public async Task A_single_collection_and_a_parameter_return_ValueTask()
    {
        var result = UnitRun.Of(
            """
            query article_ids(writer: Uuid) {
              select (from a in Article where a.writer.id == writer order by a.id select a.id)
            }

            query echo(value: Int?) {
              select value
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        var generated = string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()));

        await Assert
            .That(generated)
            .Contains(
                "public async global::System.Threading.Tasks.ValueTask<global::System.Collections.Generic.IReadOnlyList<global::System.Guid>> ArticleIds("
            );

        await Assert
            .That(generated)
            .Contains("public async global::System.Threading.Tasks.ValueTask<int?> Echo(");
    }

    [Test]
    public async Task Into_works_on_root_and_nested_subqueries()
    {
        var result = UnitRun.Of(
            """
            query articles_page(writer: Uuid) {
              select {
                items = (
                  from a in Article
                  where a.writer.id == writer
                  order by a.id
                  select a { id, writer: { name } into App.WriterSummary } into App.ArticleRow
                ),
                total = (from a in Article where a.writer.id == writer select a).Count()
              } into App.ArticlesPage
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        var generated = string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()));

        await Assert
            .That(generated)
            .Contains(
                "public async global::System.Threading.Tasks.ValueTask<global::App.ArticlesPage> ArticlesPage("
            );

        await Assert.That(generated).Contains("new global::App.ArticlesPage(");
        await Assert.That(generated).Contains("new global::App.ArticleRow(");
        await Assert.That(generated).Contains("new global::App.WriterSummary(");
        await Assert.That(generated).DoesNotContain("record ArticlesPageResult");
    }

    [Test]
    public async Task Let_before_select_shares_a_collection_or_computed_value()
    {
        var result = UnitRun.Of(
            """
            query summary(writer: Uuid) {
              let matching = (from a in Article where a.writer.id == writer select a)
              let total = matching.Count()
              select {
                total = total,
                doubled = total * 2,
                has_done = matching.Any(a => a.done)
              }
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        var generated = string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()));

        await Assert
            .That(generated)
            .Contains(
                "public async global::System.Threading.Tasks.ValueTask<SummaryResult> Summary("
            );

        await Assert.That(generated).Contains("CROSS JOIN LATERAL");
        await Assert.That(generated).Contains("AS MATERIALIZED");
    }

    [Test]
    public async Task Optional_filters_work_inside_subqueries_of_a_rowless_query()
    {
        var result = UnitRun.Of(
            """
            query search(writer: Uuid, size: Int, done: optional Bool, offset: optional Int) {
              select {
                items = (
                  from a in Article
                  where a.writer.id == writer
                  where a.done == done when done
                  order by a.id
                  skip offset when offset
                  take size
                  select a { id, title }
                ),
                total = (
                  from a in Article
                  where a.writer.id == writer
                  where a.done == done when done
                  select a
                ).Count()
              }
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        var generated = string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()));

        await Assert
            .That(generated)
            .Contains(
                "public async global::System.Threading.Tasks.ValueTask<SearchResult> Search(global::System.Guid writer, int size, bool? done = default, int? offset = default"
            );

        await Assert.That(generated).Contains("if (done != null)");
        await Assert.That(generated).Contains("if (offset != null)");
    }

    [Test]
    public async Task Group_and_session_policies_apply_to_rowless_queries()
    {
        var result = UnitRun.Of(
            """
            session tenant: Uuid;

            @postgres::policy(owner == session::tenant)
            entity Secret { id: Uuid @primary; owner: Uuid; }

            group reports {
              query summary(flag: optional Bool) {
                select {
                  total = (from s in Secret where s.owner == session::tenant select s).Count(),
                  has_any = (from a in Article where a.done == flag when flag select a).Any()
                }
              }
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        var generated = string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()));

        await Assert.That(generated).Contains("public readonly partial struct ReportsGroup");
        await Assert.That(generated).Contains("var __session = this.Session;");
        await Assert
            .That(generated)
            .Contains("__session.RequirePolicies([global::Schema.App.SecretBinding.Policed]);");

        await Assert
            .That(generated)
            .Contains(
                "var __appSessionValues = __session.SessionValues<global::Schema.App.AppSessionValues>();"
            );
    }

    [Test]
    [Arguments("query q() { select { } }", "ORM375")]
    [Arguments("query q() { select distinct (from a in Article select a).Count() }", "ORM375")]
    [Arguments("query q() { select (from a in Article select a).Count() where true }", "ORM375")]
    [Arguments("query q() { let x = 1 where true select x }", "ORM375")]
    [Arguments("query q() { let x = 1 order by x select x }", "ORM375")]
    [Arguments("query q() { let x = 1 take 1 select x }", "ORM375")]
    [Arguments("query q() { let x = 1 for update select x }", "ORM375")]
    [Arguments("query q() { select (from a in Article select a).Count() into App.Box }", "ORM059")]
    [Arguments(
        "query q() { select (from a in Article select a { id } into App.Row).Count() }",
        "ORM401"
    )]
    [Arguments(
        "query q(p: optional String) { select (from a in Article where a.title == p select a).Count() }",
        "ORM061"
    )]
    [Arguments("query q(p: optional Int) { select p }", "ORM065")]
    [Arguments(
        "query q(p: optional Int) { select (from a in Article select a { id, n = a.words + p }).Count() }",
        "ORM065"
    )]
    [Arguments(
        "query q(p: optional Int) { select { items = (from a in Article select a { id, n = a.words + p }) } }",
        "ORM065"
    )]
    [Arguments(
        "query q(p: optional Int) { from b in Article where (from a in Article where a.words == p select a).Any(a => a.id == b.id) when p select b }",
        "ORM061"
    )]
    [Arguments(
        "query q(p: optional Int) { select (from a in Article select a.words + p).Sum(x => x) }",
        "ORM065"
    )]
    [Arguments(
        "query q(p: optional String) { select (from a in Article select p).Max(x => x) }",
        "ORM065"
    )]
    [Arguments(
        "query q(p: optional Int) { let all = (from a in Article select a.words + p) select all.Min(x => x) }",
        "ORM065"
    )]
    [Arguments(
        "query q(p: optional Int) { select (from b in Article where (from a in Article select a.words + p).Sum(x => x) > b.words select b).Count() }",
        "ORM065"
    )]
    [Arguments(
        "query q(p: optional Int) { from b in Article select { id = b.id, n = (from a in Article select a.words + p).Sum(x => x) } }",
        "ORM065"
    )]
    [Arguments(
        "query q(p: optional Int) { from b in Article let n = (from a in Article select a.words + p).Max(x => x) select { id = b.id, n = n } }",
        "ORM065"
    )]
    [Arguments(
        "query q(p: optional Int) { from b in Article order by (from a in Article where a.words == p select a).Count(), b.id select b }",
        "ORM065"
    )]
    [Arguments(
        "query q(p: optional Int) { select (from a in Article select distinct a.words + p).Count() }",
        "ORM065"
    )]
    [Arguments(
        "query q(p: optional Int) { select (from a in Article select distinct a.words + p).Any() }",
        "ORM065"
    )]
    [Arguments(
        "query q(p: optional Int) { from b in Article select { id = b.id, n = (from a in Article select distinct a.words + p).Count() } }",
        "ORM065"
    )]
    [Arguments(
        "query q(p: optional Int) { from b in Article where (from a in Article select distinct a.words + p).Count() > b.words select b }",
        "ORM061"
    )]
    [Arguments(
        "query q() { select { items = (from a in Article select a { tags: { id } }) } }",
        "ORM037"
    )]
    public async Task Invalid_rowless_forms_are_reported(string unit, string expected)
    {
        var ids = UnitRun.DiagnosticIds(unit);

        await Assert.That(ids).Contains(expected);
    }

    [Test]
    public async Task A_condition_without_a_member_is_told_of_the_row_of_its_query()
    {
        var told = UnitRun.Diagnostics(
            "query q(title: String) { select (from a in Article where true select a).Count() }"
        );

        await Assert.That(told).HasSingleItem();
        await Assert.That(told[0]).Contains("'a'").And.Contains("a.id == …");
    }

    [Test]
    public async Task A_parameter_that_may_be_left_out_is_told_once_wherever_its_collection_is_read()
    {
        var told = UnitRun.DiagnosticIds(
            "query q(p: optional Int) { let all = (from a in Article select a.words + p) select { n = all.Count(), least = all.Min(x => x), items = all } }"
        );

        await Assert.That(told).IsEquivalentTo(["ORM065"]);
    }

    [Test]
    public async Task A_query_that_starts_with_nothing_is_told_what_may_start_it()
    {
        var told = UnitRun.Diagnostics("query q() { }");

        await Assert.That(told).HasSingleItem();
        await Assert.That(told[0]).Contains("expected 'from', 'let' or 'select' but found '}'");
    }
}
