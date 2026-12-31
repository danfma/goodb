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
        external view Legacy { id: Int; amount: Int }

        """;

    [Test]
    [Arguments("query q() { from l in |")]
    [Arguments("view Other { from l in |")]
    public async Task It_is_offered_as_what_is_read(string unit)
    {
        await Assert
            .That(Asked.Labels(Sales + unit))
            .Contains("Large")
            .And.Contains("Legacy")
            .And.Contains("Sale");
    }

    [Test]
    public async Task One_that_something_else_makes_is_offered_after_external()
    {
        await Assert
            .That(Asked.Labels(Sales + "external |"))
            .Contains("view")
            .And.Contains("entity");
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
            .And.DoesNotContain("Legacy")
            .And.Contains("Sale");
    }

    [Test]
    [Arguments("mutation m() { delete sales.| }")]
    [Arguments("mutation m() { insert sales.| }")]
    [Arguments("mutation m() { update sales.| }")]
    public async Task It_is_not_offered_after_its_module_as_what_is_written(string unit)
    {
        await Assert.That(Asked.Labels(Sales + unit)).DoesNotContain("Large").And.Contains("Sale");
    }

    [Test]
    [Arguments("mutation m() { delete | }")]
    [Arguments("mutation m() { delete sales.| }")]
    public async Task An_alias_of_it_is_not_offered_as_what_is_written(string unit)
    {
        const string Aliases = """
            alias Big = Large
            alias Sold = Sale

            """;

        await Assert
            .That(Asked.Labels(Sales + Aliases + unit))
            .DoesNotContain("Big")
            .And.Contains("Sold");
    }

    [Test]
    [Arguments("view Other { from l in Line select { l.id; l.| } }")]
    [Arguments("query q() { from l in Line select { l.id; l.| } }")]
    public async Task A_reference_is_offered_as_what_is_selected(string unit)
    {
        const string Lines = "entity Line { id: Int @primary; sale: Sale; note: String }\n";

        await Assert.That(Asked.Labels(Sales + Lines + unit)).Contains("sale").And.Contains("note");
    }

    [Test]
    public async Task A_reference_is_not_offered_as_what_is_returned()
    {
        const string Lines = "entity Line { id: Int @primary; sale: Sale; note: String }\n";

        await Assert
            .That(
                Asked.Labels(
                    Sales
                        + Lines
                        + "mutation m() { delete Line l where l.id == 1 returning { l.id; l.| } }"
                )
            )
            .Contains("note")
            .And.DoesNotContain("sale");
    }
}
