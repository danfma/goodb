using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// A key that names no member is reported (ORM031), whatever reads the key, and the generator goes on.
public sealed class UnknownKeyMemberTests
{
    private const string Entities =
        "module m\n"
        + ""
        + "entity Seat { row_number: Int; id: Int; rules { primary(row, id) } }\n"
        + "entity Booking { id: Int @primary; seat: Seat }\n";

    [Test]
    [Arguments("query q(s: Seat) { from b in Booking where b.seat == s select b }")]
    [Arguments("query q() { from b in Booking where b.seat == b.seat select b }")]
    [Arguments("query q(n: Int) { from b in Booking where b.seat.id == n select b }")]
    [Arguments("query q() { from b in Booking order by b.seat select b }")]
    [Arguments("query q() { from b in Booking select b { id; seat: { id } } }")]
    [Arguments("query q() { from b in Booking join s in Seat on b.seat == s select b }")]
    [Arguments("query q(s: List<Seat>) { from b in Booking where b.seat in s select b }")]
    [Arguments("mutation m(s: Seat) { insert Booking b { b.id = 1; b.seat = s } }")]
    [Arguments("mutation m(s: Seat) { update Booking b where b.id == 1 set { b.seat = s } }")]
    [Arguments("mutation m() { insert Seat s { s.row_number = 1; s.id = 1 } }")]
    [Arguments("mutation m() { insert Seat s { s.row_number = 1; s.id = 1 } returning s }")]
    [Arguments(
        "mutation m() { with s = (insert Seat x { x.row_number = 1; x.id = 1 }); "
            + "insert Booking b { b.id = 1; b.seat = s } }"
    )]
    public async Task A_key_that_names_no_member_is_reported_and_nothing_crashes(string unit)
    {
        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/m.goql", Entities + unit)
        );

        var result = driver
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Results.Single();

        await Assert.That(result.Exception).IsNull();

        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM031");
    }
}
