using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Where <c>@pure</c> stands, and what is said of it anywhere else (111).</summary>
public sealed class PureAnnotationTests
{
    private const string Elsewhere = "'@pure' goes before a 'function' of the database";
    private const string Entity = "entity Sale { id: Int @primary }";
    private const string Query = "query q() { from s in Sale select s }";

    [Test]
    [Arguments("@pure\nfunction tax(amount: Int): Int = \"tax\"")]
    [Arguments("@pure function tax(amount: Int): Int = \"tax\"")]
    [Arguments("@pure function tax(amount: Int): Int = postgres::\"app.tax\", sqlite::\"tax\"")]
    [Arguments("function pure(pure: Int): Int = \"pure\"")]
    public async Task It_stands_before_a_function_of_the_database(string function) =>
        await Assert.That(Said($"{function}\n{Entity}\n{Query}")).IsEmpty();

    [Test]
    [Arguments("@pure(true)", "ORM109")]
    [Arguments("@pure(\"tax\")", "ORM109")]
    [Arguments("@postgres::pure", "ORM381")]
    [Arguments("@table(\"t\")", "ORM108")]
    public async Task Nothing_else_is_written_there(string annotation, string id)
    {
        var said = Said(
            $"{annotation} function tax(amount: Int): Int = \"tax\"\n{Entity}\n{Query}"
        );

        await Assert.That(said.Select(x => x.Id)).IsEquivalentTo([id]);
    }

    [Test]
    public async Task A_body_is_as_pure_as_what_it_calls()
    {
        var said = Said($"@pure function twice(a: Int) {{ a + a }}\n{Entity}\n{Query}");

        await Assert.That(said.Select(x => x.Id)).IsEquivalentTo(["ORM036"]);

        await Assert
            .That(said[0].Message)
            .Contains(
                "'twice' is as pure as what it calls: write '@pure' on the functions of the database that it calls"
            );
    }

    [Test]
    public async Task One_without_a_type_is_called_for_its_effect()
    {
        var said = Said($"@pure function touch(a: Int) = \"touch\"\n{Entity}\n{Query}");

        await Assert
            .That(string.Join("\n", said))
            .IsEqualTo(
                "(ORM036, 'touch' gives nothing, so it is called for its effect: remove '@pure', or write its type)"
            );
    }

    [Test]
    [Arguments("function tax(amount: Int): Int @pure = \"tax\"")]
    [Arguments("function tax(amount: Int @pure): Int = \"tax\"")]
    [Arguments("@pure entity Other { id: Int @primary }")]
    [Arguments("entity Other { id: Int @primary @pure }")]
    [Arguments("@pure abstract entity Other { id: Int @primary }")]
    [Arguments("@pure trait Other { note: String }")]
    [Arguments("@pure record Other { note: String }")]
    [Arguments("@pure view Other { from s in Sale select { s.id } }")]
    [Arguments("@pure external view Other { id: Int }")]
    [Arguments("@pure scalar Other extending Int")]
    [Arguments("scalar Other extending Int @pure")]
    [Arguments("@pure alias Other = Int")]
    [Arguments("@pure session tenant: Int")]
    [Arguments("session tenant: Int @pure")]
    [Arguments("@pure postgres::extension citext")]
    [Arguments("@pure query other() { from s in Sale select s }")]
    [Arguments("@pure mutation other() { delete Sale s where s.id == 1 }")]
    [Arguments("@pure group others { query every() { from s in Sale select s } }")]
    [Arguments("group others { @pure query every() { from s in Sale select s } }")]
    public async Task Anywhere_else_it_is_ORM036(string declaration)
    {
        var said = Said($"{declaration}\n{Entity}\n{Query}");

        await Assert.That(string.Join("\n", said)).IsEqualTo($"(ORM036, {Elsewhere})");
    }

    [Test]
    public async Task It_does_not_go_on_a_module()
    {
        var said = SaidOf($"@pure module app\n{Entity}\n{Query}");

        await Assert.That(string.Join("\n", said)).IsEqualTo($"(ORM036, {Elsewhere})");
    }

    private static List<(string Id, string Message)> Said(string declarations) =>
        SaidOf($"module app\n{declarations}");

    private static List<(string Id, string Message)> SaidOf(string file) =>
        [
            .. GeneratorTestHarness
                .CreateDriver(new TestAdditionalText("schema/app.goql", file))
                .RunGenerators(CSharpCompilation.Create("Tests"))
                .GetRunResult()
                .Diagnostics.Select(x => (x.Id, x.GetMessage(CultureInfo.InvariantCulture))),
        ];
}
