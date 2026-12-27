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
          id: Int @primary;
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
    [Arguments("m.at < app::now()", "ORM105", "'app.now'")]
    [Arguments("m.at < app.now()", "ORM372", "the clock is std::now()")]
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
    [Arguments("m.at = app.now()", "ORM372", "'app.now', which is not declared")]
    [Arguments("m.seen = app.today()", "ORM372", "'app.today', which is not declared")]
    [Arguments("m.at = std::today()", "ORM065", "'std::today()' does not exist")]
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

    // As it is written without them, so the statement is the same.
    [Test]
    [Arguments("m.at = (std::now())")]
    [Arguments("m.title = ((std::now()))")]
    public async Task A_call_alone_is_written_without_its_parentheses(string assignment)
    {
        var source =
            Schema
            + $"\n\nmutation q() {{ update Moment m where m.id == 1 set {{ {assignment} }} }}";

        var generated = GeneratedSources(source);

        await Assert.That(generated).Contains("= now()");
        await Assert.That(generated).DoesNotContain("(now())");
    }

    [Test]
    [Arguments("m.at += std::now()", "ORM065", "std::now() is not a value to add")]
    [Arguments("m.at -= (std::today())", "ORM065", "'std::today()' does not exist")]
    public async Task No_call_is_added_to_a_member(string assignment, string id, string message)
    {
        var diagnostics = Diagnostics(
            Schema
                + $"\n\nmutation q() {{ update Moment m where m.id == 1 set {{ {assignment} }} }}"
        );

        await Assert.That(diagnostics.Single().Split(' ')[0]).IsEqualTo(id);
        await Assert.That(diagnostics[0]).Contains(message);
    }

    [Test]
    [Arguments("m.at = ", "std::today()", "ORM065")]
    [Arguments("m.at = ", "app.now()", "ORM372")]
    [Arguments("m.title = ", "std::today()", "ORM065")]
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

    [Test]
    [Arguments("at: DateTime @default(std::today());", "std::today()")]
    [Arguments("at: DateTime @min(std::today());", "std::today()")]
    public async Task An_annotation_names_the_unknown_function_and_points_at_it(
        string member,
        string call
    )
    {
        var source = $"module app; entity E {{ id: Int @primary; {member} }}";

        var diagnostic = Results(source).Single();
        var start = diagnostic.Location.GetLineSpan().StartLinePosition.Character;
        var end = diagnostic.Location.GetLineSpan().EndLinePosition.Character;

        await Assert.That(diagnostic.Id).IsEqualTo("ORM065");

        await Assert
            .That(diagnostic.GetMessage(CultureInfo.InvariantCulture))
            .IsEqualTo($"'{call}' does not exist; the only function is std::now()");

        await Assert.That(source[start..end]).IsEqualTo(call);
    }

    // A '@default' may call a function of the database (066), so it says where the clock is.
    [Test]
    public async Task A_default_that_calls_a_function_named_as_the_clock_points_at_it()
    {
        var source =
            "module app; entity E { id: Int @primary; at: DateTime @default(app::now()); }";

        var diagnostic = Results(source).Single();

        await Assert.That(diagnostic.Id).IsEqualTo("ORM156");

        await Assert
            .That(diagnostic.GetMessage(CultureInfo.InvariantCulture))
            .EndsWith("'app::now' does not exist; the clock is std::now()");
    }

    // With a module in front it is a function of the database (042), which a check does not call.
    [Test]
    [Arguments("at: DateTime @check(value < app::now());")]
    public async Task An_annotation_refuses_a_function_of_a_module_and_points_at_it(string member)
    {
        var source = $"module app; entity E {{ id: Int @primary; {member} }}";

        var diagnostic = Results(source).Single();
        var start = diagnostic.Location.GetLineSpan().StartLinePosition.Character;

        await Assert.That(diagnostic.Id).IsEqualTo("ORM374");

        await Assert
            .That(diagnostic.GetMessage(CultureInfo.InvariantCulture))
            .StartsWith("'app::now' is not called in");

        await Assert.That(source[start..]).StartsWith("app::now()");
    }

    [Test]
    public async Task A_call_alone_is_refused_beside_the_members_an_insert_leaves_out()
    {
        var diagnostics = Diagnostics(
            Schema + "\n\nmutation q() { insert Moment m { m.id = 1 m.at = std::today() } }"
        );

        await Assert
            .That(diagnostics.Count(x => x.StartsWith("ORM065 ", System.StringComparison.Ordinal)))
            .IsEqualTo(1);

        await Assert
            .That(diagnostics.Count(x => x.StartsWith("ORM026 ", System.StringComparison.Ordinal)))
            .IsGreaterThan(0);
    }

    // SQLite takes no clock in a constraint.
    [Test]
    public async Task A_check_does_not_read_the_clock()
    {
        var diagnostics = Diagnostics(
            "module app; @check(at < std::now()) entity E { id: Int @primary; at: DateTime; }"
        );

        await Assert.That(diagnostics).IsNotEmpty();
    }

    private static string GeneratedSources(string source) =>
        string.Concat(
            GeneratorTestHarness
                .CreateDriver(new TestAdditionalText("schema/app.goql", source))
                .RunGenerators(CSharpCompilation.Create("Tests"))
                .GetRunResult()
                .GeneratedTrees.Select(x => x.ToString())
        );

    private static string[] Diagnostics(string source) =>
        [.. Results(source).Select(x => $"{x.Id} {x.GetMessage(CultureInfo.InvariantCulture)}")];

    private static ImmutableArray<Diagnostic> Results(string source) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", source))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Diagnostics;
}
