using System.Linq;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Projects;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using NamingConvention = Goodb.SourceGeneration.Emit.NamingConvention;

namespace Goodb.Language.Tests;

// #116: while the other part is still being written, nothing says that the reference is half missing.
public sealed class HalfMissingReferenceUnfinishedTests
{
    private const string Unit =
        "module app; entity Seat { row: Int; col: Int; rules { primary(row, col) } } "
        + "entity Booking { id: Int @primary; seat: Seat? } "
        + "mutation m(id: Int) { update Booking b where b.id == id set { b.seat.row = null; ";

    private static readonly ProjectSettings Settings = new(
        "",
        "",
        NamingConvention.SnakeCase,
        default
    );

    [Test]
    [Arguments("")]
    [Arguments("b.")]
    [Arguments("b.seat.")]
    [Arguments("b.seat.col")]
    [Arguments("b.seat.col =")]
    [Arguments("b.seat.col = nul")]
    public async Task A_part_that_is_still_written_is_not_judged(string typed) =>
        await Assert.That(DiagnosticsOf(typed)).DoesNotContain("ORM636");

    [Test]
    public async Task The_editor_says_it_once_the_value_is_there() =>
        await Assert.That(DiagnosticsOf("b.seat.col = 1 } }")).IsEquivalentTo(["ORM636"]);

    private static string[] DiagnosticsOf(string typed) =>
        [
            .. ProjectCheck
                .Run([new ProjectFile("schema/app.goql", Unit + typed)], Settings)
                .Diagnostics.Select(x => x.Descriptor.Id),
        ];
}
