using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A syntax error in a unit of a group is the only one reported: the parser does not take the <c>}</c> of the group
/// as the end of the unit, which would read what follows as part of the group.
/// </summary>
public sealed class GroupRecoveryTests
{
    private const string After = """
        entity Widget { id: Int { constraint primary; } name: String; }

        query widgets() { from w in Widget select w }

        group others { query all() { from w in Widget select w } }
        """;

    [Test]
    [Arguments("junk")]
    [Arguments("query")]
    [Arguments("query q")]
    [Arguments("query q(")]
    [Arguments("query q()")]
    [Arguments("query q(id: Int")]
    [Arguments("query q(id Int)")]
    [Arguments("mutation")]
    [Arguments("mutation m()")]
    [Arguments("command c()")]
    [Arguments("group")]
    [Arguments("query q() { from w in Widget select w } junk")]
    [Arguments("query q() from w in Widget select w }")]
    [Arguments("mutation m(id: Int) insert Widget w { w.id = id } }")]
    [Arguments("query q() { from w in Widget select w { = } }")]
    [Arguments("query q() { from w in Widget select w { id, widget: { = } } }")]
    [Arguments("mutation m() { insrt Widget w { w.id = 1 } }")]
    [Arguments("mutation m() { insert Widget w { w.id 1 } }")]
    [Arguments("mutation m(id: Int) { delete Widget w where w.id = id }")]
    public async Task Error_before_the_brace_of_a_group_is_the_only_one(string broken)
    {
        var diagnostics = Report($"module shop;\ngroup products {{\n  {broken}\n}}\n{After}");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
    }

    [Test]
    [Arguments("junk")]
    [Arguments("query q()")]
    [Arguments("mutation m() { insert Widget w { w.id 1 } }")]
    public async Task Error_before_a_later_unit_of_the_group_is_the_only_one(string broken)
    {
        var goql =
            $"module shop;\ngroup products {{\n  {broken}\n  query q2() {{ from w in Widget select w }}\n}}\n{After}";

        await Assert.That(Report(goql)).Count().IsEqualTo(1);
    }

    [Test]
    [Arguments("query q()")]
    [Arguments("query q() { from w in Widget select w { = } }")]
    [Arguments("mutation m() { insert Widget w { w.id 1 } }")]
    public async Task Error_in_a_unit_outside_a_group_is_the_only_one(string broken)
    {
        await Assert.That(Report($"module shop;\n{broken}\n{After}")).Count().IsEqualTo(1);
    }

    // A bare `group` opens nothing, so the unit after it is read, and what is wrong with it is reported.
    [Test]
    [Arguments("group")]
    [Arguments("group products")]
    public async Task The_unit_after_a_bare_group_is_still_read(string bare)
    {
        var goql =
            $"module shop;\ngroup products {{\n  {bare}\n  query q2() {{ from w in Widget select x }}\n}}\n{After}";

        var diagnostics = Report(goql);

        await Assert.That(diagnostics).Count().IsEqualTo(2);
        await Assert.That(diagnostics[0]).Contains("ORM001");
        await Assert.That(diagnostics[1]).Contains("ORM022");
    }

    [Test]
    [Arguments("group inner { query a() { from w in Widget select w } }")]
    [Arguments("group { query a() { from w in Widget select w } }")]
    public async Task A_group_inside_a_group_is_skipped_by_its_braces(string nested)
    {
        var goql = $"module shop;\ngroup products {{\n  {nested}\n}}\n{After}";

        await Assert.That(Report(goql)).Count().IsEqualTo(1);
    }

    [Test]
    [Arguments("group")]
    [Arguments("scalar")]
    [Arguments("entity")]
    public async Task A_unit_named_like_a_keyword_is_not_taken_for_a_declaration(string name)
    {
        var broken = $"query {name}() {{ from w in Widget select x }}";

        await Assert.That(Report($"module shop;\n{broken}\n{After}")).Count().IsEqualTo(1);
        await Assert
            .That(Report($"module shop;\ngroup products {{ {broken} }}\n{After}"))
            .Count()
            .IsEqualTo(1);
    }

    [Test]
    public async Task A_stray_brace_is_still_reported()
    {
        await Assert.That(Report($"module shop;\n{After}\n}}")).Count().IsEqualTo(1);
    }

    [Test]
    public async Task A_unit_that_lacks_its_closing_brace_does_not_take_the_next_one_with_it()
    {
        var goql = $$"""
            module shop;
            group products {
              query a() { from w in Widget select w
              query b() junk
            }
            {{After}}
            """;

        await Assert.That(Report(goql)).Count().IsEqualTo(2);
    }

    [Test]
    public async Task Each_broken_unit_of_a_group_is_reported()
    {
        var diagnostics = Report(
            $"module shop;\ngroup products {{ query a() junk }}\n{After}\nquery b()"
        );

        await Assert.That(diagnostics).Count().IsEqualTo(2);
    }

    private static List<string> Report(string goql) =>
        [
            .. GeneratorTestHarness
                .CreateDriver(new TestAdditionalText("schema/app.goql", goql))
                .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
                .GetRunResult()
                .Diagnostics.Select(x => x.ToString()),
        ];
}
