using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>Feature 081: completion for <c>stream query</c> at module level and inside a <c>group</c>.</summary>
public sealed class CompletionExplicitStreamsTests
{
    private const string Schema = """
        module app;

        entity Book {
          id: Uuid @primary;
          title: String;
        }

        """;

    [Test]
    public async Task Stream_query_is_offered_at_top_level_and_inside_a_group()
    {
        var topLevel = Asked.Labels(Schema + "|");
        var inGroup = Asked.Labels(Schema + "group catalog {\n  |\n}\n");

        await Assert.That(topLevel).Contains("stream query");
        await Assert.That(topLevel).Contains("query");
        await Assert.That(inGroup).Contains("stream query");
        await Assert.That(inGroup).Contains("query");
    }

    [Test]
    public async Task After_stream_only_query_is_offered()
    {
        var topLevel = Asked.Labels(Schema + "stream |");
        var inGroup = Asked.Labels(Schema + "group catalog {\n  stream |\n}\n");

        await Assert.That(topLevel).IsEquivalentTo(["query"]);
        await Assert.That(inGroup).IsEquivalentTo(["query"]);
    }

    [Test]
    public async Task Inside_stream_query_body_normal_query_completion_works()
    {
        var clauses = Asked.Labels(
            Schema + "stream query all_books() {\n  from b in Book\n  |\n}\n"
        );

        var members = Asked.Labels(
            Schema + "stream query all_books() {\n  from b in Book\n  where b.|\n}\n"
        );

        await Assert.That(clauses).Contains("where");
        await Assert.That(clauses).Contains("select");
        await Assert.That(members).Contains("id");
        await Assert.That(members).Contains("title");
    }

    [Test]
    public async Task Start_of_stream_query_body_offers_from_and_not_let_or_select()
    {
        var labels = Asked.Labels(Schema + "stream query all_books() {\n  |\n}\n");

        await Assert.That(labels).Contains("from");
        await Assert.That(labels).DoesNotContain("let");
        await Assert.That(labels).DoesNotContain("select");
    }
}
