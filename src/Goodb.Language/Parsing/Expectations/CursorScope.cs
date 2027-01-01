using System.Collections.Generic;

namespace Goodb.SourceGeneration.Parsing.Expectations;

/// <summary>What a unit has declared until the cursor.</summary>
/// <param name="Names">The rows and <c>let</c> values in scope, and the row of a command.</param>
/// <param name="Parameters">The parameters of the unit.</param>
/// <param name="Bindings">The names bound by <c>with</c>.</param>
internal sealed record CursorScope(
    IReadOnlyList<ScopedName> Names,
    IReadOnlyList<QueryParameter> Parameters,
    IReadOnlyList<string> Bindings
)
{
    /// <summary>Whether a value of the session may be read, as it may not in a view (099).</summary>
    public bool HasSession { get; init; } = true;

    public static CursorScope Empty { get; } = new([], [], []);
}
