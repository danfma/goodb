using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>Feature 084: completion for <c>@when_deleted(delete | null)</c>.</summary>
public sealed class CompletionWhenDeletedTests
{
    private const string Header = """
        module app

        entity Account { id: Int @primary }
        entity Lead { id: Int @primary }

        """;

    [Test]
    public async Task Offers_when_deleted_on_references_and_not_on_values_or_collections()
    {
        var onReference = Asked.At(
            Header + "entity Contract { id: Int @primary; account: Account @| }"
        );

        var onValue = Asked.At(Header + "entity Contract { id: Int @primary; title: String @| }");

        var onCollection = Asked.At(
            Header + "entity Contract { id: Int @primary; accounts: Set<Account> @| }"
        );

        var item = onReference.Items.FirstOrDefault(x => x.Label == "when_deleted");

        await Assert.That(item).IsNotNull();
        await Assert.That(item!.Snippet).IsEqualTo("when_deleted($0)");
        await Assert.That(onValue.Items.Select(x => x.Label)).DoesNotContain("when_deleted");
        await Assert.That(onCollection.Items.Select(x => x.Label)).DoesNotContain("when_deleted");
    }

    [Test]
    [Arguments("account: Account @when_deleted(|);")]
    [Arguments("lead: Lead? @when_deleted(|);")]
    [Arguments("account: Account by (id) @when_deleted(|);")]
    public async Task Offers_delete_null_and_restrict_inside_when_deleted(string member)
    {
        var list = Asked.At($"{Header}entity Contract {{ id: Int @primary; {member} }}");

        await Assert
            .That(list.Items.Select(x => x.Label))
            .IsEquivalentTo(["delete", "null", "restrict"]);
    }

    [Test]
    [Arguments("account: Account |;")]
    [Arguments("lead: Lead? |;")]
    public async Task Offers_by_after_reference_type(string member)
    {
        var list = Asked.At($"{Header}entity Contract {{ id: Int @primary; {member} }}");

        await Assert.That(list.Items.Select(x => x.Label)).Contains("by");
    }

    [Test]
    public async Task Offers_nothing_after_first_argument_of_when_deleted()
    {
        var list = Asked.At(
            Header + "entity Contract { id: Int @primary; lead: Lead? @when_deleted(null, |) }"
        );

        await Assert.That(list.Items).IsEmpty();
    }
}
