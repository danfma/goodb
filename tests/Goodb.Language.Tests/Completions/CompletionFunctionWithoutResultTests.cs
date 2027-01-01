using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>A function that gives nothing (110) is offered where a mutation has a command, and nowhere else.</summary>
public sealed class CompletionFunctionWithoutResultTests
{
    private const string Schema = """
        module app
        function lock_key(key: Long) = "lock_key"
        function next(key: Long): Long = "next"
        entity Item { id: Long @primary }

        """;

    [Test]
    [Arguments("mutation m(id: Long) { | }")]
    [Arguments("mutation m(id: Long) { lock_key(id); | }")]
    [Arguments("mutation m(id: Long) { atomic { | } }")]
    public async Task It_is_offered_as_a_command(string unit)
    {
        var labels = Asked.Labels(Schema + unit);

        await Assert.That(labels).Contains("lock_key");
        await Assert.That(labels).Contains("delete");
        await Assert.That(labels).DoesNotContain("next");
    }

    [Test]
    [Arguments("query q(id: Long) { from i in Item where i.id == | select i }")]
    [Arguments("mutation m(id: Long) { delete Item i where i.id == | }")]
    public async Task It_is_not_offered_as_a_value(string unit)
    {
        var labels = Asked.Labels(Schema + unit);

        await Assert.That(labels).Contains("next");
        await Assert.That(labels).DoesNotContain("lock_key");
    }

    [Test]
    public async Task A_with_is_not_offered_it()
    {
        var labels = Asked.Labels(Schema + "mutation m(id: Long) { with n = (|) }");

        await Assert.That(labels).Contains("delete");
        await Assert.That(labels).DoesNotContain("lock_key");
    }

    [Test]
    public async Task A_query_is_not_offered_it()
    {
        await Assert
            .That(Asked.Labels(Schema + "query q(id: Long) { | }"))
            .DoesNotContain("lock_key");
    }
}
