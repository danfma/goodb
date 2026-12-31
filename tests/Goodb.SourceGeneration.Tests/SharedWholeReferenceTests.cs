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

        entity Agreement { id: Uuid @primary }

        """;

    private const string Billed = """
        trait Billed {
          tenant_id: Uuid
          term: Term by (tenant_id shared, contract.id shared, id)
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
        await Assert.That(messages[0]).Contains("'contract.id shared with contract_id'");
        await Assert.That(messages[0]).DoesNotContain("too");
    }

    [Test]
    public async Task A_reference_with_another_column_need_not_share_the_value_member()
    {
        var messages = Messages(
            "other_tenant: Uuid\n"
                + "  contract_id: Uuid\n"
                + "  deal: Contract by (tenant_id shared with other_tenant, id)\n"
                + "  term: Term by (tenant_id shared, contract.id shared with contract_id, id)"
        );

        await Assert.That(messages).IsEmpty();
    }

    [Test]
    [Arguments(
        "contract: Contract? by (tenant_id shared, id)",
        "",
        "make 'term' optional ('Term?')"
    )]
    [Arguments("contract: Contract by (tenant_id shared, id)", "?", "remove '?' from 'term'")]
    public async Task A_whole_reference_is_offered_with_the_mark_that_it_needs(
        string reference,
        string mark,
        string change
    )
    {
        var messages = Messages(
            $"term_id: Uuid\n  {reference}\n"
                + $"  term: Term{mark} by (tenant_id shared, contract.id shared, id shared with term_id)"
        );

        await Assert.That(messages.Count).IsEqualTo(1);
        await Assert.That(messages[0]).Contains($"the whole of 'contract', and {change}");
    }

    [Test]
    [Arguments("contract: Contract? by (tenant_id shared, id)", "?")]
    [Arguments("contract: Contract by (tenant_id shared, id)", "")]
    public async Task The_whole_reference_with_that_mark_is_accepted(string reference, string mark)
    {
        var messages = Messages(
            $"term_id: Uuid\n  {reference}\n"
                + $"  term: Term{mark} by (tenant_id shared, contract shared, id shared with term_id)"
        );

        await Assert.That(messages).IsEmpty();
    }

    [Test]
    public async Task A_value_member_is_offered_with_the_mark_that_it_needs()
    {
        var messages = Messages(
            "term_id: Uuid\n"
                + "  term: Term? by (tenant_id shared, contract.id shared, id shared with term_id)"
        );

        await Assert.That(messages.Count).IsEqualTo(1);

        await Assert
            .That(messages[0])
            .Contains("'contract.id shared with contract_id', and remove '?' from 'term'");
    }

    [Test]
    [Arguments("contract_id: String")]
    [Arguments("contract_id: Uuid?")]
    [Arguments("contractId: String")]
    [Arguments("deal_id: Uuid @column(\"contract_id\")")]
    [Arguments("contract: Agreement")]
    public async Task A_name_that_is_taken_is_not_offered(string member)
    {
        var messages = Messages(
            $"{member}\n  term: Term by (tenant_id shared, contract.id shared, id)"
        );

        await Assert.That(messages.Count).IsEqualTo(1);
        await Assert.That(messages[0]).Contains("'contract.id shared with <member>'");
        await Assert.That(messages[0]).DoesNotContain("contract_id");
    }

    [Test]
    public async Task A_value_member_that_can_hold_the_part_is_said_to_be_there()
    {
        var messages = Messages(
            "contract_id: Uuid\n  term: Term by (tenant_id shared, contract.id shared, id)"
        );

        await Assert.That(messages.Count).IsEqualTo(1);

        await Assert
            .That(messages[0])
            .Contains("'contract.id shared with contract_id', a value member that the owner has");
    }

    [Test]
    [Arguments("trait")]
    [Arguments("abstract entity")]
    public async Task What_two_entities_inherit_is_said_once(string declared)
    {
        var messages = Diagnosed(
            Targets
                + Billed.Replace("trait", declared, StringComparison.Ordinal)
                + "entity Bill extending Billed { id: Uuid @primary }\n"
                + "entity Credit extending Billed { id: Uuid @primary }"
        );

        await Assert.That(messages.Count).IsEqualTo(1);
        await Assert.That(messages[0]).Contains("a value member of the owner");
    }

    [Test]
    public async Task A_trait_of_another_file_is_said_once_with_the_way_to_share()
    {
        var messages = Diagnosed(
            Billed,
            Targets + "entity Bill extending Billed { id: Uuid @primary }"
        );

        await Assert.That(messages.Count).IsEqualTo(1);
        await Assert.That(messages[0]).StartsWith("ORM628");
        await Assert.That(messages[0]).Contains("'contract.id shared with contract_id'");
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

    [Test]
    public async Task A_trait_extended_in_two_other_files_is_said_once()
    {
        var messages = Diagnosed(
            Targets + Billed,
            "entity Bill extending Billed { id: Uuid @primary }",
            "entity Credit extending Billed { id: Uuid @primary }"
        );

        await Assert.That(messages.Count).IsEqualTo(1);
        await Assert.That(messages[0]).StartsWith("ORM628");
    }

    [Test]
    public async Task A_column_that_another_part_holds_is_said_to_be_held_by_the_same_member()
    {
        var messages = Messages(
            "term: Term by (tenant_id shared, contract.tenant_id shared, contract.id shared with contract_id, id)\n"
                + "  contract_id: Uuid"
        );

        await Assert.That(messages.Count).IsEqualTo(1);
        await Assert.That(messages[0]).Contains("'contract.tenant_id shared with tenant_id'");
    }

    [Test]
    public async Task A_whole_reference_that_makes_no_key_is_not_offered()
    {
        var messages = Diagnosed(
            """
            entity Contract { org: Uuid; id: Uuid; rules { primary(org, id) } }
            entity Term { id: Uuid @primary; contract: Contract; rules { unique(contract.id, id) } }
            entity Bill { id: Uuid @primary; contract: Contract; term: Term by (contract.id shared, id) }
            """
        );

        await Assert.That(messages.Count).IsEqualTo(1);
        await Assert.That(messages[0]).DoesNotContain("write 'contract shared'");
        await Assert.That(messages[0]).Contains("'contract.id shared with contract_id'");
    }

    [Test]
    public async Task The_column_that_the_reference_names_is_not_offered_to_a_member()
    {
        var messages = Messages(
            "term: Term by (tenant_id shared, contract.id shared, id) @column(\"contract_id\")"
        );

        await Assert.That(messages.Count).IsEqualTo(1);
        await Assert.That(messages[0]).Contains("'contract.id shared with <member>'");
    }

    [Test]
    public async Task No_mark_is_said_to_change_while_another_part_is_refused_too()
    {
        var messages = Diagnosed(
            """
            entity Contract { id: Uuid @primary }
            entity Plan { id: Uuid @primary }
            entity Term { id: Uuid @primary; contract: Contract; plan: Plan; rules { unique(contract, plan) } }

            entity Bill {
              id: Uuid @primary
              contract: Contract
              plan: Plan?
              term: Term? by (contract.id shared, plan.id shared)
            }
            """
        );

        await Assert.That(messages).IsNotEmpty();
        await Assert.That(string.Join(" | ", messages)).DoesNotContain("from 'term'");
    }

    [Test]
    public async Task No_other_member_is_offered_for_a_column_that_cannot_be_held_by_its_member()
    {
        var messages = Diagnosed(
            Targets
                + "entity Bill { id: Uuid @primary; tenant_id: String; contract_id: Uuid; "
                + "term: Term by (tenant_id shared, contract.tenant_id shared, contract.id shared with contract_id, id) }"
        );

        await Assert.That(messages.Count).IsEqualTo(1);
        await Assert.That(messages[0]).DoesNotContain("<member>");
    }

    [Test]
    public async Task A_member_whose_column_the_reference_names_is_not_offered()
    {
        var messages = Messages(
            "contract_id: Uuid\n"
                + "  term: Term by (tenant_id shared, contract.id shared, id) @column(\"contract_id\")"
        );

        await Assert.That(messages.Count).IsEqualTo(1);
        await Assert.That(messages[0]).Contains("'contract.id shared with <member>'");
    }

    [Test]
    public async Task The_file_of_a_trait_whose_error_another_file_says_is_left_unread()
    {
        var result = GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/billed.goql",
                    "module app\n" + Billed + "entity Unrelated { id: Uuid @primary }"
                ),
                new TestAdditionalText(
                    "schema/bill.goql",
                    "module app\nentity Bill extending Billed { id: Uuid @primary }"
                ),
                // Apart from the entity that is refused: who refers to a file with an error is left unread for that.
                new TestAdditionalText("schema/targets.goql", "module app\n" + Targets)
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        // By the names of the files: the snapshot has the text of every schema, read or not.
        var generated = string.Join("\n", result.GeneratedTrees.Select(x => x.FilePath));

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM628"]);
        await Assert.That(generated).Contains("Agreement");
        await Assert.That(generated).DoesNotContain("Unrelated");
    }

    private static List<string> Messages(string members) =>
        Diagnosed(
            $"{Targets}entity Bill {{\n  id: Uuid @primary\n  tenant_id: Uuid\n  {members}\n}}"
        );

    // What the generator says of the files of one module.
    private static List<string> Diagnosed(params string[] files)
    {
        var result = GeneratorTestHarness
            .CreateDriver([
                .. files.Select(
                    (declarations, i) =>
                        new TestAdditionalText($"schema/app{i}.goql", "module app\n" + declarations)
                ),
            ])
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
