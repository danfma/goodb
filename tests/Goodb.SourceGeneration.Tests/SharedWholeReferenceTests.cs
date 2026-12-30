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
    [Arguments("tenant_id shared, nothing.id shared", "needs 'with'")]
    public async Task Any_other_part_keeps_one_error(string part, string says)
    {
        var messages = Messages($"tenant_id_2: Uuid\n  term: Term by ({part}, id)");

        await Assert
            .That(messages.Count(x => x.StartsWith("ORM628", StringComparison.Ordinal)))
            .IsEqualTo(1);

        await Assert.That(string.Join(" | ", messages)).Contains(says);
        await Assert.That(messages.Count).IsEqualTo(1);
    }

    [Test]
    public async Task An_optional_member_before_the_refused_part_adds_no_error()
    {
        var messages = Messages(
            "org: Uuid?\n"
                + "  contract: Contract by (tenant_id shared, id)\n"
                + "  term: Term? by (tenant_id shared with org, contract.id shared)"
        );

        await Assert.That(messages.Count).IsEqualTo(1);
        await Assert.That(messages[0]).StartsWith("ORM628");
    }

    [Test]
    public async Task A_reference_that_would_clash_with_another_part_is_not_offered()
    {
        var messages = Messages(
            "other_tenant: Uuid\n"
                + "  deal: Contract by (tenant_id shared with other_tenant, id)\n"
                + "  term: Term by (tenant_id shared, contract.id shared, id)"
        );

        await Assert.That(messages.Count).IsEqualTo(1);
        await Assert.That(messages[0]).DoesNotContain("contract shared with deal");
        await Assert.That(messages[0]).Contains("share 'contract_id' in 'deal' too");
    }

    [Test]
    public async Task An_optional_reference_is_said_to_lose_its_mark()
    {
        var messages = Messages(
            "contract: Contract? by (tenant_id shared, id)\n"
                + "  term: Term by (tenant_id shared, contract.id shared, id)"
        );

        await Assert.That(messages.Count).IsEqualTo(1);
        await Assert
            .That(messages[0])
            .Contains("share 'contract_id' in 'contract' too, without '?'");
    }

    [Test]
    public async Task Without_any_reference_no_reference_is_named()
    {
        var messages = Messages("term: Term by (tenant_id shared, contract.id shared, id)");

        await Assert.That(messages.Count).IsEqualTo(1);
        await Assert.That(messages[0]).DoesNotContain("too");
    }

    [Test]
    public async Task A_part_of_several_columns_is_not_said_to_be_held_by_one_member()
    {
        const string schema = """
            module app

            entity Deal { a: Int; b: Int; rules { primary(a, b) } }
            entity Contract { id: Int @primary; deal: Deal; rules { unique(deal, id) } }
            entity Term { id: Int @primary; contract: Contract by (deal, id); rules { unique(contract, id) } }
            entity Bill { id: Int @primary; term: Term by (contract.deal shared, contract.id, id) }
            """;

        var result = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", schema))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        var messages = result
            .Diagnostics.Select(x => $"{x.Id} {x.GetMessage(CultureInfo.InvariantCulture)}")
            .ToList();

        await Assert
            .That(messages.Count(x => x.Contains("ORM628", StringComparison.Ordinal)))
            .IsEqualTo(1);

        await Assert.That(string.Join(" | ", messages)).DoesNotContain("contract_deal");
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
