using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Messages and generated code the reviews of 016 found wanting.</summary>
public sealed class ReviewFindingsTests
{
    [Test]
    [Arguments("order by a.title take @n")]
    [Arguments("order by a.title skip @n")]
    [Arguments("where a.words == 1 when @n")]
    [Arguments("where a.words in @n")]
    public async Task A_prefixed_parameter_shows_its_corrected_spelling(string clauses)
    {
        var diagnostics = UnitRun.Diagnostics(
            $"query q(n: optional Int) {{ from a in Article {clauses} select a }}"
        );

        await Assert
            .That(diagnostics[0])
            .IsEqualTo(
                "ORM060 '@n': '@n' is written 'n': a parameter or a 'with' binding is used by its name alone"
            );
    }

    [Test]
    public async Task A_parameter_called_nameof_still_compiles()
    {
        var generated = UnitRun.Generated(
            "query q(nameof: Int) { from a in Article order by a.title take nameof select a }"
        );

        await Assert.That(generated).Contains("ThrowIfNegative(@nameof, \"nameof\")");
    }

    [Test]
    public async Task A_type_error_in_a_check_points_at_the_expression()
    {
        var diagnostics = UnitRun.SchemaDiagnostics(
            "entity Price { id: Uuid @primary; label: JsonText @check(label == label) }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM030 '==':");
    }

    [Test]
    public async Task A_check_that_does_not_parse_is_reported_once()
    {
        var diagnostics = UnitRun.SchemaDiagnostics(
            "entity Price { id: Uuid @primary; a: Int @check(a ^ 1 > 0) }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
    }

    [Test]
    [Arguments("check;", "'check'")]
    [Arguments("check(a > 0 a);", "'check('")]
    public async Task A_check_without_its_expression_is_one_located_error(
        string rule,
        string expected
    )
    {
        var diagnostics = UnitRun.SchemaDiagnostics(
            $$"""
            entity Price {
              id: Uuid @primary;
              a: Int;

              rules {
                {{rule}}
              }
            }
            """
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert
            .That(diagnostics[0])
            .StartsWith("ORM001")
            .And.Contains(expected)
            .And.DoesNotContain("@check");
    }

    [Test]
    [Arguments("where a.done in true")]
    [Arguments("where a.words in false")]
    public async Task Only_a_declared_parameter_is_suggested_after_in(string clause)
    {
        var diagnostics = UnitRun.Diagnostics(
            $"query q(n: Int) {{ from a in Article {clause} select a }}"
        );

        await Assert.That(diagnostics[0]).StartsWith("ORM001");
    }

    // Every place a check can be written has to reject it with a diagnostic, never take the generator down.
    [Test]
    [Arguments("scalar Code extending String @check(value > 0)")]
    [Arguments("scalar Code extending String @check(); entity P { id: Uuid @primary; c: Code }")]
    [Arguments("abstract entity Base { a: Int; rules { check(missing > 0) } }")]
    [Arguments(
        "abstract entity Base { a: Int @check(a == \"x\") } entity P extending Base { id: Uuid @primary }"
    )]
    [Arguments("entity P { id: Uuid @primary; a: Int @check(nothing > 0) }")]
    public async Task A_bad_check_never_crashes_the_generator(string declarations)
    {
        var diagnostics = UnitRun.Diagnostics(declarations);

        await Assert
            .That(diagnostics.Any(x => x.StartsWith("CS8785", System.StringComparison.Ordinal)))
            .IsFalse();
    }
}
