using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>099: a view is offered where rows are read, and nowhere that a table or a key is asked for.</summary>
public sealed class CompletionViewTests
{
    private const string Sales = """
        module sales
        entity Sale { id: Int @primary; amount: Int }
        view Large { from s in Sale where s.amount > 10 select { s.id; s.amount } }

        """;

    [Test]
    [Arguments("query q() { from l in |")]
    [Arguments("view Other { from l in |")]
    public async Task It_is_offered_as_what_is_read(string unit)
    {
        await Assert.That(Asked.Labels(Sales + unit)).Contains("Large").And.Contains("Sale");
    }

    [Test]
    [Arguments("entity Note { id: Int @primary; about: | }")]
    [Arguments("entity Note { id: Int @primary; seen: List<|> }")]
    [Arguments("record Note { about: | }")]
    [Arguments("query q(about: |) { from s in Sale select s }")]
    [Arguments("mutation m() { delete | }")]
    public async Task It_is_not_offered_as_what_has_a_table(string declaration)
    {
        await Assert
            .That(Asked.Labels(Sales + declaration))
            .DoesNotContain("Large")
            .And.Contains("Sale");
    }
}
