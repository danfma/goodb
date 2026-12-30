using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A part of a target key that is a part of a reference, as <c>contract.id</c>, written as shared in a way that the
/// language does not have: the one error says which way it has (#144).
/// </summary>
public sealed class SharedWholeReferenceTests
{
    private const string Targets = """
        entity Contract { id: Uuid @primary; tenant_id: Uuid; rules { unique(tenant_id, id) } }

        entity Term {
          id: Uuid @primary
          tenant_id: Uuid
          contract: Contract by (tenant_id shared, id)

          rules {
            unique(tenant_id, contract, id)
          }
        }

        """;

    [Test]
    public async Task A_whole_reference_is_shared()
    {
        var messages = Messages(
            "contract: Contract by (tenant_id shared, id)\n"
                + "  term: Term? by (tenant_id shared, contract shared, id)"
        );

        await Assert.That(messages).IsEmpty();
    }

    [Test]
    [Arguments("contract.id shared with contract.id", "ORM628")]
    [Arguments("contract.id shared", "ORM628")]
    [Arguments("contract.id shared with contract", "ORM351")]
    [Arguments("contract.id shared with nothing", "ORM351")]
    public async Task A_part_of_a_reference_that_the_owner_has_says_to_share_the_whole(
        string part,
        string code
    )
    {
        var messages = Messages(
            "contract: Contract by (tenant_id shared, id)\n"
                + $"  term: Term by (tenant_id shared, {part}, id)"
        );

        await Assert.That(messages.Count).IsEqualTo(1);
        await Assert.That(messages[0]).StartsWith(code);
        await Assert.That(messages[0]).Contains("write 'contract shared'");
    }

    [Test]
    [Arguments("contract.id shared with contract.id")]
    [Arguments("contract.id shared")]
    public async Task A_reference_of_another_name_is_named_after_with(string part)
    {
        var messages = Messages(
            "deal: Contract by (tenant_id shared, id)\n"
                + $"  term: Term by (tenant_id shared, {part}, id)"
        );

        await Assert.That(messages.Count).IsEqualTo(1);
        await Assert.That(messages[0]).Contains("write 'contract shared with deal'");
    }

    [Test]
    public async Task Each_of_two_references_to_the_entity_is_offered()
    {
        var messages = Messages(
            "first: Contract by (tenant_id shared, id)\n"
                + "  second: Contract by (tenant_id shared, id)\n"
                + "  term: Term by (tenant_id shared, contract.id shared, id)"
        );

        await Assert.That(messages.Count).IsEqualTo(1);
        await Assert
            .That(messages[0])
            .Contains("'contract shared with first' or 'contract shared with second'");
    }

    [Test]
    [Arguments("", "contract.id shared")]
    [Arguments("contract: Contract? by (tenant_id shared, id)", "contract.id shared")]
    [Arguments(
        "contract: Contract? by (tenant_id shared, id)",
        "contract.id shared with contract.id"
    )]
    [Arguments("contract: Contract? by (tenant_id shared, id)", "contract.id shared with contract")]
    public async Task Without_a_reference_to_share_it_says_to_share_a_value_member(
        string reference,
        string part
    )
    {
        var messages = Messages($"{reference}\n  term: Term by (tenant_id shared, {part}, id)");

        await Assert.That(messages.Count).IsEqualTo(1);
        await Assert.That(messages[0]).Contains("'contract.id shared with contract_id'");
        await Assert.That(messages[0]).DoesNotContain("write 'contract shared'");
    }

    [Test]
    public async Task The_value_member_that_it_says_is_accepted()
    {
        var messages = Messages(
            "contract_id: Uuid\n"
                + "  contract: Contract by (tenant_id shared, id shared with contract_id)\n"
                + "  term: Term by (tenant_id shared, contract.id shared with contract_id, id)"
        );

        await Assert.That(messages).IsEmpty();
    }

    [Test]
    [Arguments("tenant_id shared with contract.id", "'with' takes a member of 'Bill'")]
    [Arguments("nothing.id shared", "needs 'with'")]
    public async Task Any_other_part_keeps_one_error(string part, string says)
    {
        var messages = Messages($"term: Term by ({part}, id)");

        await Assert
            .That(messages.Count(x => x.StartsWith("ORM628", StringComparison.Ordinal)))
            .IsEqualTo(1);
        await Assert
            .That(messages.Single(x => x.StartsWith("ORM628", StringComparison.Ordinal)))
            .Contains(says);
    }

    private static List<string> Messages(string members)
    {
        var declarations =
            $"{Targets}entity Bill {{\n  id: Uuid @primary\n  tenant_id: Uuid\n  {members}\n}}";

        var result = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", "module app\n" + declarations))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        return
        [
            .. result.Diagnostics.Select(x =>
                $"{x.Id} {x.GetMessage(CultureInfo.InvariantCulture)}"
            ),
        ];
    }
}
