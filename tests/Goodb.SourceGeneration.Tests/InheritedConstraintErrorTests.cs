using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>An error of a constraint that entities inherit is told once, where it is written (012).</summary>
public sealed class InheritedConstraintErrorTests
{
    [Test]
    [Arguments("abstract entity A { @max_length(1) v: Int; }", "ORM030")]
    [Arguments("abstract entity A { @min(\"x\") v: Int; }", "ORM058")]
    [Arguments("abstract entity A { @range(1) v: Int; }", "ORM118")]
    [Arguments("@unique(w) abstract entity A { v: Int; }", "ORM031")]
    [Arguments("@check(w > 0) abstract entity A { v: Int; }", "ORM031")]
    [Arguments("@check(v > \"x\") abstract entity A { v: Int; }", null)]
    [Arguments("@primary(v) abstract entity A { v: Int?; }", "ORM036")]
    [Arguments("abstract entity A { @primary v: Int?; }", "ORM036")]
    [Arguments("@unique(v, v) abstract entity A { v: Int; }", "ORM036")]
    public async Task It_is_told_once(string abstractEntity, string? id)
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; {abstractEntity} entity E extending A {{ own: Int; }} "
                + "entity F extending A { other: Int; }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);

        if (id is not null)
        {
            await Assert.That(diagnostics.Single()).StartsWith(id + " ");
        }
    }

    // What names the entity names the one where the constraint is written.
    [Test]
    public async Task It_is_told_of_the_entity_that_writes_it()
    {
        var diagnostics = Filled.Diagnostics(
            "module d; @unique(w) abstract entity A { v: Int; } "
                + "entity E extending A { own: Int; } entity F extending A { other: Int; }"
        );

        await Assert.That(diagnostics.Single()).Contains("entity 'A'");
    }

    // 'x' is a member of the heirs alone, so the rule fails in each for what 'x' is there.
    [Test]
    [Arguments("String", "Bool", 3)]
    [Arguments("String", "String", 2)]
    public async Task Different_reasons_of_two_heirs_are_each_told(
        string first,
        string second,
        int told
    )
    {
        var diagnostics = Filled.Diagnostics(
            "module d; @check(x > 0) abstract entity A { v: Int; } "
                + $"entity E extending A {{ x: {first}; }} entity F extending A {{ x: {second}; }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(told);
    }

    [Test]
    public async Task A_reason_of_an_heir_beside_that_of_the_abstract_entity_is_told()
    {
        var diagnostics = Filled.Diagnostics(
            "module d; abstract entity A { @generated v: Int?; } "
                + "entity E extending A { @primary id: Int; } "
                + "entity F extending A { @primary id: Int; }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(2);
    }

    // Each heir makes its own second key of the inherited one, so each has its own reason.
    [Test]
    public async Task Two_heirs_with_second_keys_of_their_own_are_each_told()
    {
        var diagnostics = Filled.Diagnostics(
            "module d; @primary(v) abstract entity A { v: Int; } "
                + "entity E extending A { @primary x: Int; } entity F extending A { @primary y: Int; }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(2);
    }
}
