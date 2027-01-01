using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>No two types of one namespace have one name, and every entity has a name a type can have.</summary>
public sealed class GeneratedTypeNameTests
{
    private const string Key = "id: Int @primary;";

    [Test]
    [Arguments(
        "entity QResult { K } entity A { K } query q() { from a in A select { x = a.id } }",
        "QResult"
    )]
    [Arguments(
        "entity QResult { K } entity A { K } query q() { from a in A select { a.id } }",
        "QResult"
    )]
    [Arguments("entity AppQueries { K } query q() { from a in AppQueries select a }", "AppQueries")]
    [Arguments(
        "entity AppCommands { K } mutation m(x: Int) { delete AppCommands a where a.id == x }",
        "AppCommands"
    )]
    [Arguments("entity X { K } entity XBinding { K }", "XBinding")]
    [Arguments(
        "entity A { K } entity GQResult { K } group g { query q() { from a in A select { x = a.id } } }",
        "GQResult"
    )]
    [Arguments(
        "entity A { K } group g { query q() { from a in A select { x = a.id } } } query g_q() { from a in A select { y = a.id } }",
        "GQResult"
    )]
    [Arguments(
        "entity A { K } entity MResult { K } mutation m(x: Int) { delete A a where a.id == x returning one { a.id } }",
        "MResult"
    )]
    [Arguments(
        "entity A { K owner: A?; ownerB: A?; b: A? } query q() { from a in A select a { owner: { b: { id } }; ownerB: { id } } }",
        "QResultOwnerB"
    )]
    [Arguments(
        "entity A { K } entity QResult { K } query q() { from e in (from a in A select { a.id }) select e }",
        "QResult"
    )]
    [Arguments(
        "entity A { K } entity QResult { K } query q() { from e in (from a in A select { a.id }) also (from a in A select { a.id }) select distinct e }",
        "QResult"
    )]
    [Arguments(
        "entity A { K } entity QResultList { K } query q() { let late = (from a in A select { a.id }); from b in A select { b.id; list = late } }",
        "QResultList"
    )]
    [Arguments(
        "entity A { K r: A? } entity QResultR { K } query q() { from a in A select a { r: { id } } }",
        "QResultR"
    )]
    [Arguments(
        "entity A { K bs: Set<B> } entity B { K owner: A } entity QResultBs { K } query q() { from a in A select a { bs: { id } } }",
        "QResultBs"
    )]
    [Arguments(
        "entity A { K r: A? } query q() { from a in A select a { r: { id } } } query q_result_r() { from a in A select { a.id } } query q_result_r_x() { from a in A select a }",
        null
    )]
    public async Task Two_types_of_one_name_are_refused(string declarations, string? name)
    {
        var diagnostics = Diagnostics(declarations);

        if (name is null)
        {
            await Assert.That(diagnostics).IsEmpty();
            return;
        }

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM131"]);
        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains($"'{name}'");
    }

    // A type that is not written takes no name.
    [Test]
    [Arguments(
        "entity AppQueries { K } mutation m(x: Int) { delete AppQueries a where a.id == x }"
    )]
    [Arguments("entity AppCommands { K } query q() { from a in AppCommands select a }")]
    [Arguments("entity QResult { K } query q() { from a in QResult select a }")]
    public async Task A_name_no_type_takes_is_free(string declarations)
    {
        await Assert.That(Errors(declarations)).IsEmpty();
    }

    [Test]
    [Arguments("class")]
    [Arguments("event")]
    [Arguments("int")]
    [Arguments("string")]
    [Arguments("extension")]
    [Arguments("file")]
    [Arguments("partial")]
    [Arguments("record")]
    [Arguments("required")]
    [Arguments("scoped")]
    [Arguments("var")]
    [Arguments("Equals")]
    [Arguments("GetHashCode")]
    public async Task An_entity_name_no_type_can_have_is_refused(string name)
    {
        var diagnostics = Diagnostics($"entity {name} {{ K }}");

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM115"]);
        await Assert
            .That(diagnostics[0].Location.GetLineSpan().StartLinePosition.Line)
            .IsEqualTo(1);
    }

    [Test]
    [Arguments("entity async { K }")]
    [Arguments("entity await { K }")]
    [Arguments("entity dynamic { K }")]
    [Arguments("entity nameof { K }")]
    [Arguments("entity value { K }")]
    [Arguments("entity yield { K }")]
    [Arguments("entity notnull { K }")]
    [Arguments("entity ToString { K }")]
    [Arguments("entity Equals { n: Int }")]
    [Arguments("entity GetHashCode { n: Int }")]
    public async Task An_entity_name_a_type_can_have_compiles(string entity)
    {
        var name = entity.Split(' ')[1];

        await Assert.That(Errors($"{entity} query q() {{ from {name} a select a }}")).IsEmpty();
    }

    private static string Source(string declarations) =>
        "module app\n" + declarations.Replace(" K ", " " + Key + " ", StringComparison.Ordinal);

    private static IReadOnlyList<Diagnostic> Errors(string declarations) =>
        GeneratedCodeCompilation.Errors(Source(declarations), string.Empty);

    private static System.Collections.Immutable.ImmutableArray<Diagnostic> Diagnostics(
        string declarations
    ) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", Source(declarations)))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Diagnostics;
}
