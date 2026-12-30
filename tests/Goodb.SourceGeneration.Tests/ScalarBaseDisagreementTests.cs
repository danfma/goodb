using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// Files of one module that declare a scalar with different bases: the error is at the declarations and names both, and
/// what takes the scalar adds none (issue #131).
/// </summary>
public sealed class ScalarBaseDisagreementTests
{
    private const string Text = "module a\n\nscalar S extending String\n";

    private const string Number = "module a\n\nscalar S extending Int\n";

    [Test]
    public async Task Each_declaration_names_both_bases_when_nothing_takes_the_scalar()
    {
        var diagnostics = Diagnostics(Text, Number);

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM660", "ORM660"]);

        await Assert
            .That(diagnostics.Select(x => x.Location.GetLineSpan().Path).Order())
            .IsEquivalentTo(["schema/f0.goql", "schema/f1.goql"]);

        foreach (var diagnostic in diagnostics)
        {
            var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);

            await Assert.That(message).Contains("'String' (f0.goql)");
            await Assert.That(message).Contains("'Int' (f1.goql)");
        }
    }

    [Test]
    public async Task A_base_that_is_an_alias_of_another_module_is_named_by_what_it_stands_for()
    {
        var diagnostics = Diagnostics(
            "module platform\n\nalias Code = Int\n",
            Text,
            "module a\n\nscalar S extending platform.Code\n"
        );

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM660", "ORM660"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("'Int' (f2.goql)");
    }

    [Test]
    public async Task An_alias_of_the_same_base_is_no_disagreement()
    {
        var diagnostics = Diagnostics(
            Text,
            "module a\n\nalias Words = String\n\nscalar S extending Words\n"
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("query q(x: S) { from e in E where e.id == 1 select e }")]
    [Arguments("query q(x: List<S>) { from e in E where e.id == 1 select e }")]
    [Arguments("query q(x: S) { from e in E where e.name == x select e }")]
    [Arguments("mutation m(x: S) { update E e where e.id == 1 set { e.name = x } }")]
    [Arguments("entity F { id: Int @primary; value: S }")]
    [Arguments(
        "entity F { id: S @primary }\nquery q(x: S) { from f in F where f.id == x select f }"
    )]
    [Arguments("entity F { id: Int @primary; values: Set<S> }")]
    [Arguments(
        "session current: S\nquery q() { from e in E where e.name == session::current select e }"
    )]
    [Arguments(
        "record R { value: S }\nquery q(x: List<R>) { from e in E where e.id == 1 select e }"
    )]
    public async Task What_takes_the_scalar_adds_no_error_of_its_own(string uses)
    {
        var diagnostics = Diagnostics(
            Text,
            Number,
            "module a\n\nentity E { id: Int @primary; name: String }\n\n" + uses
        );

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM660", "ORM660"]);
    }

    [Test]
    [Arguments("query q(x: S) { from e in E where e.id == 1 select e }")]
    [Arguments("entity F { id: Int @primary; value: S }")]
    public async Task The_file_of_a_declaration_adds_no_error_of_its_own(string uses)
    {
        var diagnostics = Diagnostics(Text + "\nentity E { id: Int @primary }\n\n" + uses, Number);

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM660", "ORM660"]);
    }

    [Test]
    [Arguments("query q(x: S) { from e in E where e.id == 1 select e }")]
    [Arguments("query q(x: a.S) { from e in E where e.id == 1 select e }")]
    [Arguments("entity F { id: Int @primary; value: S }")]
    [Arguments("entity F { id: Int @primary; value: a.S }")]
    public async Task Another_module_adds_no_error_of_its_own(string uses)
    {
        var diagnostics = Diagnostics(
            Text,
            Number,
            "module b\n\nentity E { id: Int @primary }\n\n" + uses
        );

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM660", "ORM660"]);
    }

    private static Diagnostic[] Diagnostics(params string[] files) =>
        [
            .. GeneratorTestHarness
                .CreateDriver([
                    .. files.Select((x, i) => new TestAdditionalText($"schema/f{i}.goql", x)),
                ])
                .RunGenerators(CSharpCompilation.Create("Tests"))
                .GetRunResult()
                .Diagnostics.OrderBy(x => x.Location.GetLineSpan().Path),
        ];
}
