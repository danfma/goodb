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

        @postgres::policy(id == session::buffet_id)
        entity Buffet { id: Int @primary; name: String; lines: Set<Line>(owner: buffet); }
        entity Line { id: Int @primary; buffet: Buffet; spare: Buffet?; n: Int; }

        @primary(buffet, number)
        entity Shelf { buffet: Buffet; number: Int; label: String; }
        entity Jar { id: Int @primary; shelf: Shelf; spare: Shelf?; }
        entity Tin { id: Int @primary; buffet: Buffet; shelf: Shelf(buffet: buffet)?; }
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
    [Arguments("query q() { from b in Buffet select { m = b.lines.Sum(x => x.spare.id) } }")]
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

    // Without the snapshot of the schema, which holds the text of the unit.
    private static async Task<string> SourceAsync(string unit)
    {
        var result = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", Schema + "\n" + unit))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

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
}
