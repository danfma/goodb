using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>std::now()</c> is an instant wherever a unit compares or computes a value.</summary>
public sealed class NowExpressionTests
{
    private const string Schema = """
        module app;

        scalar Stamp extending DateTime;

        entity Moment {
          @primary id: Int;
          at: DateTime;
          stamp: Stamp;
          seen: DateTime?;
          wall: LocalDateTime;
          day: Date;
          hour: Time;
          title: String;
        }
        """;

    [Test]
    [Arguments("query q() { from m in Moment where m.at < std::now() select m }")]
    [Arguments("query q() { from m in Moment where std::now() >= m.stamp select m }")]
    [Arguments("query q() { from m in Moment where (m.seen ?? std::now()) != m.at select m }")]
    [Arguments("mutation q() { delete Moment m where m.at < std::now() }")]
    [Arguments("mutation q() { update Moment m where m.id == 1 set { m.seen = (std::now()) } }")]
    [Arguments(
        "mutation q(flag: Bool) { insert Moment m { m.id = 1 m.at = flag ? std::now() : std::now() m.stamp = std::now() m.wall = \"2024-01-01T00:00\" m.day = \"2024-01-01\" m.hour = \"00:00\" m.title = \"t\" } }"
    )]
    public async Task It_is_compared_and_computed_with_as_a_DateTime(string unit)
    {
        var source = Schema + "\n\n" + unit;

        var diagnostics = Diagnostics(source);

        await Assert.That(diagnostics).IsEmpty();

        await Assert.That(GeneratedCodeCompilation.Errors(source, string.Empty).ToList()).IsEmpty();
    }

    [Test]
    [Arguments("m.day < std::now()", "ORM065", "DateTime")]
    [Arguments("m.hour < std::now()", "ORM065", "DateTime")]
    [Arguments("m.title == std::now()", "ORM065", "DateTime")]
    [Arguments("m.wall < std::now()", "ORM048", "std::now()")]
    [Arguments("m.at < std::today()", "ORM065", "the only function is std::now()")]
    [Arguments("m.at < app::now()", "ORM065", "the only function is std::now()")]
    [Arguments("m.at < std::now() + 1", "ORM065", "two numbers")]
    [Arguments("std::now() > \"2024-01-01T00:00:00Z\"", "ORM071", "reads no member")]
    [Arguments("m.at in [std::now()]", "ORM001", "holds literals")]
    [Arguments("m.at < std::now(1)", "ORM001", "expected ')'")]
    public async Task What_is_no_instant_is_refused(string predicate, string id, string message)
    {
        var diagnostics = Diagnostics(
            Schema + $"\n\nquery q() {{ from m in Moment where {predicate} select m }}"
        );

        await Assert.That(diagnostics.Select(x => x.Split(' ')[0]).First()).IsEqualTo(id);
        await Assert.That(diagnostics[0]).Contains(message);
    }

    // An assignment holds a function to the same name as a condition does.
    [Test]
    [Arguments("m.at = app::now()", "ORM065", "'app::now()' does not exist")]
    [Arguments("m.seen = app::today()", "ORM065", "'app::today()' does not exist")]
    [Arguments("m.at = std::today()", "ORM059", "std::today")]
    public async Task An_assignment_takes_no_function_of_another_library(
        string assignment,
        string id,
        string message
    )
    {
        var diagnostics = Diagnostics(
            Schema
                + $"\n\nmutation q() {{ update Moment m where m.id == 1 set {{ {assignment} }} }}"
        );

        await Assert.That(diagnostics.Single().Split(' ')[0]).IsEqualTo(id);
        await Assert.That(diagnostics[0]).Contains(message);
    }

    [Test]
    [Arguments("m.title = std::now()")]
    [Arguments("m.title = (std::now())")]
    public async Task A_text_takes_it_alone_with_parentheses_or_without(string assignment)
    {
        var diagnostics = Diagnostics(
            Schema
                + $"\n\nmutation q() {{ update Moment m where m.id == 1 set {{ {assignment} }} }}"
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("m.at = ", "std::today()", "ORM059")]
    [Arguments("m.wall = ", "std::now()", "ORM049")]
    [Arguments("m.day = ", "std::now()", "ORM058")]
    public async Task A_refused_call_is_pointed_at(string target, string call, string id)
    {
        var source =
            Schema
            + $"\n\nmutation q() {{ update Moment m where m.id == 1 set {{ {target}{call} }} }}";

        var diagnostic = Results(source).Single();
        var span = diagnostic.Location.GetLineSpan().StartLinePosition;
        var line = source.Split('\n')[span.Line];

        await Assert.That(diagnostic.Id).IsEqualTo(id);
        await Assert.That(line[span.Character..]).StartsWith(call);
    }

    // SQLite takes no clock in a constraint.
    [Test]
    public async Task A_check_does_not_read_the_clock()
    {
        var diagnostics = Diagnostics(
            "module app; @check(at < std::now()) entity E { @primary id: Int; at: DateTime; }"
        );

        await Assert.That(diagnostics).IsNotEmpty();
    }

    private static string[] Diagnostics(string source) =>
        [.. Results(source).Select(x => $"{x.Id} {x.GetMessage(CultureInfo.InvariantCulture)}")];

    private static ImmutableArray<Diagnostic> Results(string source) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", source))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Diagnostics;
}
