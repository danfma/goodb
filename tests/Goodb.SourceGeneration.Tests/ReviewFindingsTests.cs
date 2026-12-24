using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Messages and generated code the reviews of 016 found wanting.</summary>
public sealed class ReviewFindingsTests
{
    [Test]
    [Arguments("order by a.title take n")]
    [Arguments("order by a.title skip n")]
    [Arguments("where a.words == 1 when n")]
    [Arguments("where a.words in n")]
    public async Task An_unprefixed_parameter_shows_its_corrected_spelling(string clauses)
    {
        var diagnostics = UnitRun.Diagnostics(
            $"query q(@n: optional Int) {{ from a in Article {clauses} select a }}"
        );

        await Assert
            .That(diagnostics[0])
            .IsEqualTo("ORM043 'n': Parameter 'n' must be written '@n'");
    }

    [Test]
    public async Task A_parameter_called_nameof_still_compiles()
    {
        var generated = UnitRun.Generated(
            "query q(@nameof: Int) { from a in Article order by a.title take @nameof select a }"
        );

        await Assert.That(generated).Contains("ThrowIfNegative(@nameof, \"nameof\")");
    }

    [Test]
    public async Task A_type_error_in_a_check_points_at_the_expression()
    {
        var diagnostics = UnitRun.SchemaDiagnostics(
            "entity Price { id: Uuid { constraint primary; } label: JsonText; constraint check (label == label); }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM030 '==':");
    }

    [Test]
    public async Task A_check_that_does_not_parse_is_reported_once()
    {
        var diagnostics = UnitRun.SchemaDiagnostics(
            "entity Price { id: Uuid { constraint primary; } a: Int; constraint check (a + 1 > 0); }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
    }
}
