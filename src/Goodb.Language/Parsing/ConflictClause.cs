using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>The <c>on conflict</c> of an insert (023), with a target or without one (063).</summary>
/// <param name="Key">The members of the conflict key, in the order written; empty without a target.</param>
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
    /// <summary>Whether no target is written, so that a conflict on any unique key counts (063).</summary>
    public bool IsForAnyKey { get; init; }

    /// <summary>The name of the row, which the condition reads members by.</summary>
    public string Alias { get; init; } = string.Empty;

    /// <summary>The <c>where</c> after the key, which tells the partial unique index that is meant (063).</summary>
    public Expression? Condition { get; init; }

    /// <summary>Whether the parser left out an assignment of the <c>update</c> block (036).</summary>
    public bool LeavesAssignmentsOut { get; init; }
}
