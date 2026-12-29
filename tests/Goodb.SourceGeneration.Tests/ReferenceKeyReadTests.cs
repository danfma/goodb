using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// The key of a to-one reference is in columns of the row that refers. What reads members of that key alone joins
/// nothing, and what reads any other member of the target joins it.
/// </summary>
public sealed class ReferenceKeyReadTests
{
    private const string Schema = """
        module app;

        session buffet_id: Int;

        entity Buffet { id: Int @primary; name: String; lines: Set<Line>(owner: buffet); rules { postgres::policy(id == session::buffet_id); } }
        entity Line { id: Int @primary; buffet: Buffet; spare: Buffet?; n: Int; }

        entity Shelf { buffet: Buffet; number: Int; label: String; rules { primary(buffet, number); } }
        entity Jar { id: Int @primary; shelf: Shelf; spare: Shelf?; }
        entity Tin { id: Int @primary; buffet: Buffet; shelf: Shelf? by (buffet shared, number); }

        entity Slot { buffet: Buffet; shelf: Shelf by (buffet shared, number); note: String; rules { primary(buffet, shelf); } }
        entity Pin { id: Int @primary; slot: Slot; }
        """;

    [Test]
    [Arguments("query q(id: Int) { from l in Line where l.buffet.id == id select l }")]
    [Arguments("query q() { from l in Line where l.buffet.id == session::buffet_id select l }")]
    [Arguments("query q() { from l in Line order by l.buffet.id, l.spare.id select l }")]
    [Arguments("query q() { from l in Line select { a = l.buffet.id, b = l.spare.id } }")]
    [Arguments("query q() { from l in Line let a = l.buffet.id where a > 1 select { a = a } }")]
    [Arguments("query q() { from l in Line select l { id, buffet: { id }, spare: { id } } }")]
    [Arguments("query q() { from j in Jar select j { shelf: { number, buffet: { id } } } }")]
    [Arguments("query q() { from t in Tin select t { id, shelf: { number, buffet: { id } } } }")]
    [Arguments(
        "query q(b: Int) { from t in Tin where t.shelf.buffet.id == b select { s = t.shelf.number } }"
    )]
    [Arguments(
        "query q() { from b in Buffet select { m = sum(from x in b.lines select x.spare.id) } }"
    )]
    // A value of a part of the key that shares its other column.
    [Arguments("query q() { from p in Pin select { n = p.slot.shelf.number } }")]
    [Arguments("query q() { from p in Pin select p { slot: { shelf: { number } } } }")]
    [Arguments("mutation m(n: Int) { delete Pin p where p.slot.shelf.number == n }")]
    [Arguments("mutation m(id: Int) { update Line l where l.buffet.id == id set { l.n = 1 } }")]
    [Arguments("mutation m(id: Int) { delete Line l where l.spare.id == id }")]
    [Arguments(
        "mutation m() { update Line l where l.buffet.id == session::buffet_id set { l.n = 1 } returning l }"
    )]
    public async Task A_member_of_the_key_is_read_from_the_row(string unit)
    {
        var source = await SourceAsync(unit);

        await Assert.That(source).DoesNotContain("JOIN");
        await Assert.That(source).DoesNotContain("EXISTS");
    }

    [Test]
    [Arguments("query q() { from l in Line where l.buffet.name == \"a\" select l }")]
    [Arguments("query q() { from l in Line order by l.spare.name select l }")]
    [Arguments("query q() { from l in Line select l { buffet: { id, name } } }")]
    [Arguments("query q() { from l in Line select l { buffet: { id, lines: { id } } } }")]
    [Arguments("mutation m() { delete Line l where l.buffet.name == \"a\" }")]
    public async Task Another_member_of_the_target_joins_it(string unit)
    {
        await Assert.That(await SourceAsync(unit)).Contains("JOIN");
    }

    // The key is one value, whether the row that refers or the one that is joined gives it.
    [Test]
    [Arguments(
        "query q() { from l in Line order by l.buffet.id select distinct l { buffet: { id, name } } }"
    )]
    [Arguments(
        "query q() { from l in Line order by l.spare.id select distinct l { spare: { id, name } } }"
    )]
    [Arguments(
        "query q() { from l in Line let b = l.buffet.id order by b select distinct l { buffet: { id, name } } }"
    )]
    [Arguments(
        "query q() { from j in Jar order by j.shelf.number, j.shelf.buffet.id select distinct j { shelf: { number, label, buffet: { id } } } }"
    )]
    [Arguments(
        "query q() { from b in Buffet select { r = (from l in Line order by l.buffet.id select distinct l { buffet: { id, name } }) } }"
    )]
    public async Task A_distinct_result_is_ordered_by_the_key_that_it_selects(string unit)
    {
        await Assert.That(await SourceAsync(unit)).Contains("SELECT DISTINCT");
    }

    // The row holds a buffet where its shelf, which shares it, is not there: the two are not one value.
    [Test]
    [Arguments(
        "query q() { from t in Tin order by t.buffet.id select distinct t { shelf: { label, buffet: { id } } } }"
    )]
    [Arguments(
        "query q() { from t in Tin order by t.buffet.id select distinct t { shelf: { number, buffet: { id } } } }"
    )]
    [Arguments(
        "query q() { from t in Tin order by t.shelf.buffet.id select distinct t { buffet: { id } } }"
    )]
    public async Task A_shared_column_is_not_the_key_of_a_reference_that_may_be_missing(string unit)
    {
        var diagnostics = Result(unit)
            .Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)
            .Select(x => x.Id);

        await Assert.That(diagnostics).IsEquivalentTo(["ORM144"]);
    }

    // Without the snapshot of the schema, which holds the text of the unit.
    private static async Task<string> SourceAsync(string unit)
    {
        var result = Result(unit);

        // A unit that does not build has no SQL, which would pass for one that joins nothing.
        await Assert
            .That(result.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error))
            .IsEmpty();

        return string.Join(
            '\n',
            result
                .GeneratedTrees.Select(x => x.ToString())
                .Where(x => !x.Contains("SchemaSource"))
                .SelectMany(x => x.Split('\n'))
                .Where(x => x.Contains("SELECT ") || x.Contains("UPDATE ") || x.Contains("DELETE "))
        );
    }

    private static GeneratorDriverRunResult Result(string unit) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", Schema + "\n" + unit))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
