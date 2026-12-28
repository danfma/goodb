using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>What <c>on conflict</c> does when a conflicting row exists (023, 080).</summary>
internal enum ConflictAction
{
    /// <summary><c>ignore</c> — leave the existing row and return nothing for it.</summary>
    Ignore,

    /// <summary><c>update { … }</c> — update the existing row.</summary>
    Update,

    /// <summary><c>keep</c> — leave the existing row untouched and return it (080).</summary>
    Keep,
}

/// <summary>The <c>on conflict</c> of an insert (023, 080), with a target or without one (063).</summary>
/// <param name="Key">The members of the conflict key, in the order written; empty without a target.</param>
/// <param name="Action">What the insert does when a conflicting row exists.</param>
/// <param name="Assignments">What the <c>update</c> block writes to the existing row; empty for <c>ignore</c> and <c>keep</c>.</param>
/// <param name="Location">Where <c>on</c> is.</param>
internal sealed record ConflictClause(
    EquatableArray<string> Key,
    ConflictAction Action,
    EquatableArray<Assignment> Assignments,
    LocationInfo Location
)
{
    /// <summary>Whether the existing row is left as it is and omitted from the result (<c>ignore</c>).</summary>
    public bool IsIgnore => Action == ConflictAction.Ignore;

    /// <summary>Whether the existing row is updated (<c>update { … }</c>).</summary>
    public bool IsUpdate => Action == ConflictAction.Update;

    /// <summary>Whether the existing row is left untouched and returned (<c>keep</c>, 080).</summary>
    public bool IsKeep => Action == ConflictAction.Keep;

    /// <summary>Whether no target is written, so that a conflict on any unique key counts (063).</summary>
    public bool IsForAnyKey { get; init; }

    /// <summary>The name of the row, which the condition reads members by.</summary>
    public string Alias { get; init; } = string.Empty;

    /// <summary>The <c>where</c> after the key, which tells the partial unique index that is meant (063).</summary>
    public Expression? Condition { get; init; }

    /// <summary>Whether the parser left out an assignment of the <c>update</c> block (036).</summary>
    public bool LeavesAssignmentsOut { get; init; }

    /// <summary>Whether this clause was written in the legacy <c>on conflict</c> syntax (temporary until step 2 removes it).</summary>
    public bool IsLegacy { get; init; }
}
