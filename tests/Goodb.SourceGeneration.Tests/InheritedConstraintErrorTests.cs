using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>An error of a constraint that entities inherit is told once, where it is written (012).</summary>
public sealed class InheritedConstraintErrorTests
{
    [Test]
    [Arguments("abstract entity A { v: Int @max_length(1); }", "ORM030")]
    [Arguments("abstract entity A { v: Int @min(\"x\"); }", "ORM058")]
    [Arguments("abstract entity A { v: Int @range(1); }", "ORM118")]
    [Arguments("abstract entity A { v: Int; rules { unique(w); } }", "ORM031")]
    [Arguments("abstract entity A { v: Int; rules { check(w > 0); } }", "ORM031")]
    [Arguments("abstract entity A { v: Int @check(v > \"x\"); }", null)]
    [Arguments("abstract entity A { v: Int? @primary; }", "ORM036")]
    [Arguments("abstract entity A { v: Int? @primary; }", "ORM036")]
    [Arguments("abstract entity A { v: Int; rules { unique(v, v); } }", "ORM036")]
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
            "module d; abstract entity A { v: Int; rules { unique(w); } } "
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
            "module d; abstract entity A { v: Int; rules { check(x > 0); } } "
                + $"entity E extending A {{ x: {first}; }} entity F extending A {{ x: {second}; }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(told);
    }

    [Test]
    public async Task A_reason_of_an_heir_beside_that_of_the_abstract_entity_is_told()
    {
        var diagnostics = Filled.Diagnostics(
            "module d; abstract entity A { v: Int? @generated; } "
                + "entity E extending A { id: Int @primary; } "
                + "entity F extending A { id: Int @primary; }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(2);
    }

    // Each heir makes its own second key of the inherited one, so each has its own reason.
    [Test]
    public async Task Two_heirs_with_second_keys_of_their_own_are_each_told()
    {
        var diagnostics = Filled.Diagnostics(
            "module d; abstract entity A { v: Int @primary; } "
                + "entity E extending A { x: Int @primary; } entity F extending A { y: Int @primary; }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(2);
    }
}
