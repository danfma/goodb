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

    [Test]
    [Arguments("m: Missing;")]
    [Arguments("m: Missing?;")]
    [Arguments("m: Set<Missing>;")]
    public async Task A_missing_target_is_told_once_where_it_is_written(string member)
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; abstract entity A {{ {member} }} abstract entity B extending A {{ }} "
                + "entity E extending B { @primary id: Int; } entity F extending A { @primary id: Int; }"
        );

        await Assert.That(diagnostics.Single()).StartsWith("ORM002 ");
    }

    [Test]
    public async Task A_missing_target_written_twice_is_told_twice()
    {
        var diagnostics = Filled.Diagnostics(
            "module d; entity E { @primary id: Int; m: Missing; } entity F { @primary id: Int; m: Missing; }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(2);
    }

    [Test]
    [Arguments("to_string: Int;", "ORM115")]
    [Arguments("a_b: Int; @column(\"other\") aB: Int;", "ORM028")]
    [Arguments("xmin: Int;", "ORM116")]
    [Arguments("v: Int; @column(\"v\") w: Int;", "ORM013")]
    public async Task A_name_that_an_inherited_member_cannot_have_is_told_once(
        string members,
        string id
    )
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; abstract entity A {{ {members} }} "
                + "entity E extending A { @primary id: Int; } entity F extending A { @primary id: Int; }"
        );

        await Assert.That(diagnostics.Single()).StartsWith($"{id} ");
    }

    // Each entity has its own member here, so each is told.
    [Test]
    public async Task A_name_that_two_entities_write_is_told_twice()
    {
        var diagnostics = Filled.Diagnostics(
            "module d; entity E { @primary id: Int; to_string: Int; } "
                + "entity F { @primary id: Int; to_string: Int; }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(2);
    }

    // The member is at fault only for the entity that has its name.
    [Test]
    public async Task An_inherited_member_named_as_one_of_the_entities_is_told()
    {
        var diagnostics = Filled.Diagnostics(
            "module d; abstract entity A { e: Int; to_string: Int; } "
                + "entity F extending A { @primary id: Int; } entity E extending A { @primary id: Int; }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(2);
        await Assert
            .That(diagnostics.Count(x => x.Contains("the type that holds it")))
            .IsEqualTo(1);
    }
}
