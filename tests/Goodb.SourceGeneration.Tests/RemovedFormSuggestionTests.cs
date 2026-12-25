using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>An old form is replaced only by annotations that exist.</summary>
public sealed class RemovedFormSuggestionTests
{
    private const string Id = "@primary id: Int;";

    [Test]
    [Arguments("@primary id: Int db;")]
    [Arguments("@primary id: Int db();")]
    public async Task A_removed_db_without_a_name_suggests_no_annotation_that_does_not_exist(
        string member
    )
    {
        var diagnostics = Filled.Diagnostics($"module d; entity E {{ {member} }}");

        await Assert.That(diagnostics.Single()).StartsWith("ORM105 ");
        await Assert.That(diagnostics.Single()).Contains("'@primary id: Int;'");
        await Assert.That(diagnostics.Single()).DoesNotContain("@db");
        await Assert.That(diagnostics.Single()).DoesNotContain("no annotation");
    }

    [Test]
    [Arguments("annotation foo(\"bar\");", "'scalar S extending Int;'")]
    [Arguments("constraint expression(\"bar\");", "'scalar S extending Int;'")]
    public async Task An_old_statement_of_a_scalar_that_no_annotation_says_is_not_suggested(
        string statement,
        string newText
    )
    {
        var diagnostics = Filled.Diagnostics($"module d; scalar S extending Int {{ {statement} }}");

        await Assert.That(diagnostics.Single()).StartsWith("ORM105 ");
        await Assert.That(diagnostics.Single()).Contains(newText);
        await Assert.That(diagnostics.Single()).Contains("no annotation");
        await Assert.That(diagnostics.Single()).DoesNotContain("@foo");
        await Assert.That(diagnostics.Single()).DoesNotContain("@expression");
    }

    [Test]
    [Arguments("a: Int { annotation foo(\"bar\"); }")]
    [Arguments("a: Int; annotation foo(\"bar\");")]
    public async Task An_old_statement_of_a_member_or_entity_that_no_annotation_says_is_not_suggested(
        string members
    )
    {
        var diagnostics = Filled.Diagnostics($"module d; entity E {{ {Id} {members} }}");

        await Assert.That(diagnostics.Single()).StartsWith("ORM105 ");
        await Assert.That(diagnostics.Single()).DoesNotContain("@foo");
        await Assert.That(diagnostics.Single()).Contains("no annotation");
    }
}
