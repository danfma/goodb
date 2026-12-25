using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What a filled member of an abstract entity is held to (029), extended or not.</summary>
public sealed class AbstractMemberRuleTests
{
    [Test]
    [Arguments("@default(\"x\") v: Int;", "ORM058")]
    [Arguments("@default(300) v: Byte;", "ORM058")]
    [Arguments("@default(std::now()) v: String;", "ORM156")]
    [Arguments("@generated v: String;", "ORM155")]
    [Arguments("@primary @generated v: Int?;", "ORM155")]
    [Arguments("@concurrency v: Int?;", "ORM157")]
    [Arguments("@primary @concurrency v: Int;", "ORM157")]
    [Arguments("@primary @default(1) v: Int;", "ORM156")]
    public async Task The_rules_of_a_member_hold_without_an_entity_that_extends_it(
        string member,
        string id
    )
    {
        var diagnostics = Filled.Diagnostics($"module d; abstract entity A {{ {member} }}");

        await Assert.That(diagnostics.Single().Split(' ')[0]).IsEqualTo(id);
    }

    [Test]
    [Arguments("@default(\"x\") v: Int;", "ORM058")]
    [Arguments("@default(std::now()) v: String;", "ORM156")]
    [Arguments("@generated v: String;", "ORM155")]
    [Arguments("@concurrency v: Int?;", "ORM157")]
    public async Task An_error_of_an_inherited_member_is_told_once(string member, string id)
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; abstract entity A {{ {member} }} "
                + "entity E extending A { @primary id: Int; } entity F extending A { @primary id: Int; }"
        );

        await Assert.That(diagnostics.Single().Split(' ')[0]).IsEqualTo(id);
    }

    // Only the entity that extends it says what the whole key is.
    [Test]
    [Arguments("abstract entity A { @generated v: Int; }")]
    [Arguments("abstract entity A { @generated v: Int; } @primary(v) entity E extending A { }")]
    public async Task What_depends_on_the_whole_key_waits_for_the_entity(string schema)
    {
        await Assert.That(Filled.Diagnostics($"module d; {schema}")).IsEmpty();
    }

    [Test]
    public async Task A_key_that_an_entity_makes_of_two_members_is_told_once()
    {
        var diagnostics = Filled.Diagnostics(
            "module d; abstract entity A { @generated v: Int; } "
                + "@primary(v, w) entity E extending A { w: Int; } "
                + "@primary(v, w) entity F extending A { w: Int; }"
        );

        await Assert.That(diagnostics.Single()).StartsWith("ORM155 ");
    }
}
