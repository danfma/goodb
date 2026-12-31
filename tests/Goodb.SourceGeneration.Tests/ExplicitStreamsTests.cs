using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Explicit streams: <c>query</c> with <c>from</c> gives a list, <c>stream query</c> gives a stream (081).</summary>
public sealed class ExplicitStreamsTests
{
    [Test]
    public async Task Query_with_from_emits_ValueTask_list_calling_QueryListAsync_without_async_or_copy()
    {
        var result = UnitRun.Of(
            """
            query articles_by_price() {
              from a in Article order by a.price select a
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        var queries = QueriesTree(result);

        await Assert
            .That(queries)
            .Contains(
                "public global::System.Threading.Tasks.ValueTask<global::System.Collections.Generic.IReadOnlyList<Article>> ArticlesByPrice("
            );

        await Assert.That(queries).DoesNotContain("public async ");

        await Assert
            .That(queries)
            .Contains("return __session.QueryListAsync(__query, cancellationToken);");

        await Assert.That(queries).DoesNotContain(".QueryAsync(");
        await Assert.That(queries).DoesNotContain("ToList");
        await Assert.That(queries).DoesNotContain("ToArray");
    }

    [Test]
    public async Task Stream_query_with_from_emits_IAsyncEnumerable_calling_QueryAsync()
    {
        var result = UnitRun.Of(
            """
            stream query all_articles() {
              from a in Article order by a.id select a
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        var queries = QueriesTree(result);

        await Assert
            .That(queries)
            .Contains(
                "public global::System.Collections.Generic.IAsyncEnumerable<Article> AllArticles("
            );

        await Assert
            .That(queries)
            .Contains("return __session.QueryAsync(__query, cancellationToken);");
    }

    [Test]
    public async Task Stream_and_list_queries_work_inside_a_group()
    {
        var result = UnitRun.Of(
            """
            group catalog {
              query list_articles() {
                from a in Article order by a.id select a
              }

              stream query stream_articles() {
                from a in Article order by a.id select a
              }
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        var queries = QueriesTree(result);

        await Assert
            .That(queries)
            .Contains(
                "public global::System.Threading.Tasks.ValueTask<global::System.Collections.Generic.IReadOnlyList<Article>> ListArticles("
            );

        await Assert
            .That(queries)
            .Contains("return __session.QueryListAsync(__query, cancellationToken);");

        await Assert
            .That(queries)
            .Contains(
                "public global::System.Collections.Generic.IAsyncEnumerable<Article> StreamArticles("
            );

        await Assert
            .That(queries)
            .Contains("return __session.QueryAsync(__query, cancellationToken);");
    }

    [Test]
    public async Task Stream_remains_free_as_a_member_parameter_alias_group_and_unit_name()
    {
        var result = GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/app.goql",
                    """
                    module app

                    entity Channel {
                      id: Uuid @primary
                      stream: String
                    }

                    query stream(stream: String) {
                      from c in Channel where c.stream == stream select c
                    }

                    query aliased_stream() {
                      from stream in Channel select stream
                    }

                    group channels {
                      stream query stream(stream: String) {
                        from s in Channel where s.stream == stream select s
                      }
                    }

                    mutation write_stream(id: Uuid, stream: String) {
                      insert Channel c { c.id = id; c.stream = stream } returning c.id
                    }
                    """
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        await Assert.That(result.Diagnostics).IsEmpty();

        var groupResult = GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/app.goql",
                    """
                    module app

                    entity Channel { id: Uuid @primary }

                    group stream {
                      query list_channels() { from c in Channel select c }
                    }
                    """
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        await Assert.That(groupResult.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Annotation_on_stream_query_is_refused()
    {
        var result = UnitRun.Of(
            """
            @table("x")
            stream query all_articles() {
              from a in Article select a
            }
            """
        );

        await Assert.That(result.Diagnostics).IsNotEmpty();
    }

    [Test]
    public async Task Stream_before_invalid_word_reports_syntax_error_and_recovers()
    {
        var result = GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/app.goql",
                    """
                    module app

                    stream entity Channel {
                      id: Uuid @primary;
                    }

                    query list_channels() {
                      from c in Channel select c
                    }
                    """
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM001");
        await Assert.That(result.Diagnostics.Select(x => x.Id)).DoesNotContain("ORM584");
        await Assert.That(result.Diagnostics.Select(x => x.Id)).DoesNotContain("ORM004");
    }

    [Test]
    public async Task Stream_before_rowless_query_reports_ORM584()
    {
        var result = UnitRun.Of(
            """
            stream query article_count() {
              select count(from a in Article)
            }

            stream query with_let() {
              let n = count(from a in Article)
              select n
            }

            query valid_after() {
              from a in Article select a
            }
            """
        );

        await Assert.That(result.Diagnostics.Where(x => x.Id == "ORM584").Count()).IsEqualTo(2);

        await Assert.That(result.Diagnostics.Where(x => x.Id != "ORM584")).IsEmpty();
    }

    [Test]
    public async Task Stream_before_mutation_reports_ORM584_at_module_and_in_group()
    {
        var result = UnitRun.Of(
            """
            stream mutation remove_article(id: Uuid) {
              delete Article a where a.id == id
            }

            group catalog {
              stream mutation remove_grouped(id: Uuid) {
                delete Article a where a.id == id
              }

              stream query grouped_rowless() {
                select count(from a in Article)
              }
            }

            query valid_after() {
              from a in Article select a
            }
            """
        );

        await Assert.That(result.Diagnostics.Where(x => x.Id == "ORM584").Count()).IsEqualTo(3);

        await Assert.That(result.Diagnostics.Where(x => x.Id != "ORM584")).IsEmpty();
    }

    [Test]
    public async Task List_and_stream_of_the_same_query_emit_identical_SQL()
    {
        var listResult = UnitRun.Of(
            """
            query items(limit: Int) {
              from a in Article order by a.price take limit select a { id; price }
            }
            """
        );

        var streamResult = UnitRun.Of(
            """
            stream query items(limit: Int) {
              from a in Article order by a.price take limit select a { id; price }
            }
            """
        );

        await Assert.That(listResult.Diagnostics).IsEmpty();
        await Assert.That(streamResult.Diagnostics).IsEmpty();

        var listTree = QueriesTree(listResult);
        var streamTree = QueriesTree(streamResult);

        await Assert
            .That(
                streamTree
                    .Replace(
                        "global::System.Collections.Generic.IAsyncEnumerable<ItemsResult>",
                        "global::System.Threading.Tasks.ValueTask<global::System.Collections.Generic.IReadOnlyList<ItemsResult>>"
                    )
                    .Replace(".QueryAsync(", ".QueryListAsync(")
            )
            .IsEqualTo(listTree);
    }

    [Test]
    public async Task Recovery_after_incomplete_schema_declaration_preserves_stream_modifier()
    {
        // The entity is of a file without an error, as a unit over one of a file with an error is left out (#240).
        var result = GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/article.goql",
                    "module app\n\nentity Article { id: Uuid @primary }"
                ),
                new TestAdditionalText(
                    "schema/app.goql",
                    """
                    module app

                    record Broken

                    stream query all_articles() {
                      from a in Article select a
                    }
                    """
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        await Assert
            .That(QueriesTree(result))
            .Contains("global::System.Collections.Generic.IAsyncEnumerable<Article> AllArticles(");
    }

    private static string QueriesTree(Microsoft.CodeAnalysis.GeneratorDriverRunResult result) =>
        result.GeneratedTrees.Single(x => x.FilePath.Contains("Queries.")).ToString();
}
