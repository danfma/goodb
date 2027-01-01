using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>
/// The row that a computed member of an entity reads as <c>this</c> (106): the path to it in the scope of the read, where
/// each member of the body is read as one of the unit.
/// </summary>
/// <param name="Path">The alias of the row, and the references from it to the row that is read.</param>
/// <param name="IsConditional">Whether what follows the path is read with <c>?.</c>, as after a left join.</param>
/// <param name="Location">Where the member is read.</param>
internal sealed record BodyRow(
    EquatableArray<NameSegment> Path,
    bool IsConditional,
    LocationInfo Location
)
{
    /// <summary>The path alone.</summary>
    public NameExpression Name => new(Path, Location);

    /// <summary>What a name of the body, which starts with <c>this</c>, is called in the scope of the read.</summary>
    public NameExpression NameOf(NameExpression written) =>
        written with
        {
            Segments = new EquatableArray<NameSegment>([
                .. Path,
                .. written.Segments.Skip(1).Select((x, i) => i == 0 ? First(x) : x),
            ]),
            Location = Location,
            IsOfBody = true,
        };

    private NameSegment First(NameSegment written) =>
        new(written.Text, written.Location, IsConditional);

    /// <summary>Whether a name of a body is the row, or is read of it.</summary>
    public static bool IsReadBy(NameExpression written) =>
        written.Segments[0].Text == WrittenFunction.This;
}
