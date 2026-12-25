using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>The <c>on conflict (…)</c> of an insert (023).</summary>
/// <param name="Key">The members of the conflict key, in the order written.</param>
/// <param name="IsIgnore">Whether the existing row is left as it is (<c>ignore</c>).</param>
/// <param name="Assignments">What the <c>update</c> block writes to the existing row; empty for <c>ignore</c>.</param>
/// <param name="Location">Where <c>on</c> is.</param>
internal sealed record ConflictClause(
    EquatableArray<string> Key,
    bool IsIgnore,
    EquatableArray<Assignment> Assignments,
    LocationInfo Location
)
{
    /// <summary>Whether the parser left out an assignment of the <c>update</c> block (036).</summary>
    public bool LeavesAssignmentsOut { get; init; }
}
