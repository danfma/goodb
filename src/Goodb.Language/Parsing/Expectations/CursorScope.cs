using System.Collections.Generic;

namespace Goodb.SourceGeneration.Parsing.Expectations;

/// <summary>What a unit has declared until the cursor.</summary>
/// <param name="Names">The rows, the <c>let</c> values and the parameters of lambdas, and the row of a command.</param>
/// <param name="Parameters">The parameters of the unit.</param>
/// <param name="Bindings">The names bound by <c>with</c>.</param>
internal sealed record CursorScope(
    IReadOnlyList<ScopedName> Names,
    IReadOnlyList<QueryParameter> Parameters,
    IReadOnlyList<string> Bindings
)
{
    public static CursorScope Empty { get; } = new([], [], []);
}
