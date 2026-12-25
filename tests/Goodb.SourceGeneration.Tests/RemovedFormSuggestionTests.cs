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

    // What an annotation does not take is not suggested: written, it would be refused.
    [Test]
    [Arguments("a: Int { annotation column(\"a\", \"extra\"); }", "column")]
    [Arguments("a: Int { annotation column(5); }", "column")]
    [Arguments("a: Int { annotation column; }", "column")]
    [Arguments("a: Int { constraint max; }", "max")]
    [Arguments("a: Int { constraint range(max = 10); }", "range")]
    [Arguments("a: Int { constraint concurrency(1); }", "concurrency")]
    [Arguments("a: String { constraint max_length(-1); }", "max_length")]
    [Arguments("a: Int { constraint min(0) as \"\"; }", "min")]
    public async Task What_the_annotation_does_not_take_is_not_suggested(string member, string name)
    {
        var diagnostics = Filled.Diagnostics($"module d; entity E {{ {Id} {member} }}");
        var removed = diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal));

        await Assert.That(removed).DoesNotContain($"@{name} a:");
        await Assert.That(removed).DoesNotContain($"@{name}(");
        await Assert.That(removed).Contains($"without '{name}', whose arguments '@{name}'");
    }

    // A '@max' without its value is what is left after the syntax error.
    [Test]
    public async Task An_old_statement_with_a_missing_value_is_not_suggested()
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; entity E {{ {Id} a: Int {{ constraint max(max = ); }} }}"
        );

        await Assert
            .That(diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal)))
            .DoesNotContain("@max a:");
    }

    [Test]
    public async Task A_check_without_an_expression_is_not_suggested_to_the_entity()
    {
        var diagnostics = Filled.Diagnostics($"module d; entity E {{ {Id} constraint check; }}");

        await Assert
            .That(diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal)))
            .Contains("write nothing, as '@check' does not take what was said here");
    }

    [Test]
    public async Task A_modifier_written_twice_is_suggested_once()
    {
        var diagnostics = Filled.Diagnostics("module d; entity E { id: Int primary primary; }");
        var removed = diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal));

        await Assert.That(removed).Contains("'@primary id: Int;'");
    }
}
