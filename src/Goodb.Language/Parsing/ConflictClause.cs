using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>What <c>matched by … else</c> does when a matching row exists (023, 080, 083).</summary>
internal enum ConflictAction
{
    /// <summary><c>else discard</c> — leave the existing row and return nothing for it.</summary>
    Ignore,

    /// <summary><c>else update { … }</c> — update the existing row.</summary>
    Update,

    /// <summary><c>else keep</c> — leave the existing row untouched and return it (080).</summary>
    Keep,
}

/// <summary>What happens when the <c>if</c> condition of <c>else update</c> does not hold (083 FR-012).</summary>
internal enum ConflictFallback
{
    /// <summary>Leave the row untouched and omit it from the result (<c>else discard</c>, default).</summary>
    Discard,

    /// <summary>Leave the row untouched and return the stored row (<c>else keep</c>).</summary>
    Keep,
}

/// <summary>A member named in <c>except</c> after <c>same</c> (083 FR-006).</summary>
/// <param name="Name">The member name (without alias).</param>
/// <param name="Location">Where the member is written.</param>
internal sealed record ExceptedMember(string Name, LocationInfo Location);

/// <summary>The <c>matched by … else</c> of an insert (023, 063, 080, 083).</summary>
/// <param name="Key">The members of <c>matched by</c>, in the order written; empty for targetless <c>else discard</c>.</param>
/// <param name="Action">What the insert does when a matching row exists.</param>
/// <param name="Assignments">What <c>else update</c> writes to the existing row; empty for <c>discard</c> and <c>keep</c>.</param>
/// <param name="Location">Where <c>matched</c> (or <c>else</c> when targetless) is.</param>
internal sealed record ConflictClause(
    EquatableArray<string> Key,
    ConflictAction Action,
    EquatableArray<Assignment> Assignments,
    LocationInfo Location
)
{
    /// <summary>Whether the existing row is left as it is and omitted from the result (<c>else discard</c>).</summary>
    public bool IsIgnore => Action == ConflictAction.Ignore;

    /// <summary>Whether the existing row is updated (<c>else update { … }</c>).</summary>
    public bool IsUpdate => Action == ConflictAction.Update;

    /// <summary>Whether the existing row is left untouched and returned (<c>else keep</c>, 080).</summary>
    public bool IsKeep => Action == ConflictAction.Keep;

    /// <summary>
    /// Whether a matching row may be left untouched and omitted from the result: <c>else discard</c>, or
    /// <c>else update … if …</c> without <c>else keep</c> (083 FR-012, FR-017).
    /// </summary>
    public bool MayDiscard =>
        IsIgnore
        || (IsUpdate && UpdateCondition is not null && Fallback == ConflictFallback.Discard);

    /// <summary>
    /// Whether a matching row that is not updated is fetched untouched and returned: <c>else keep</c>, or
    /// <c>else update … if … else keep</c> (083 FR-012, FR-018).
    /// </summary>
    public bool KeepsRefusedRow =>
        IsKeep || (IsUpdate && UpdateCondition is not null && Fallback == ConflictFallback.Keep);

    /// <summary>Whether no <c>matched by</c> is written, so that any unique key counts (<c>else discard</c>, 063).</summary>
    public bool IsForAnyKey { get; init; }

    /// <summary>The name of the row, which the condition reads members by.</summary>
    public string Alias { get; init; } = string.Empty;

    /// <summary>The <c>where</c> after <c>matched by</c>, which tells the partial unique index that is meant (063).</summary>
    public Expression? Condition { get; init; }

    /// <summary>The <c>if</c> condition of <c>else update</c> (083 FR-010..FR-012), or null when unconditional.</summary>
    public Expression? UpdateCondition { get; init; }

    /// <summary>Where <c>if</c> stands in <c>else update</c>.</summary>
    public LocationInfo? UpdateConditionLocation { get; init; }

    /// <summary>What happens when <see cref="UpdateCondition"/> does not hold.</summary>
    public ConflictFallback Fallback { get; init; } = ConflictFallback.Discard;

    /// <summary>Whether <c>else update</c> starts with <c>same</c> (083 FR-005).</summary>
    public bool CopiesAssignments { get; init; }

    /// <summary>The members named in <c>except</c> after <c>same</c> (083 FR-006).</summary>
    public EquatableArray<ExceptedMember> Except { get; init; }

    /// <summary>Whether the secondary branch (<c>else update</c> or <c>else insert</c>) had an explicit <c>{ … }</c> block.</summary>
    public bool HasBlock { get; init; } = true;

    /// <summary>Whether this clause was authored as <c>update … matched by … else insert</c> (083 FR-003, FR-020).</summary>
    public bool IsFromUpdate { get; init; }

    /// <summary>How many leading assignments on the command came from <c>matched by member == value</c> (083 FR-003).</summary>
    public int MatchedByAssignmentCount { get; init; }

    /// <summary>What is said of a value of <c>matched by member == value</c> that may be missing.</summary>
    public static string MissingKeyValue(string member) =>
        $"the value of '{member}' may be missing, and a missing value meets no row";

    /// <summary>Whether the parser left out an assignment of the <c>else update</c> block (036).</summary>
    public bool LeavesAssignmentsOut { get; init; }
}
