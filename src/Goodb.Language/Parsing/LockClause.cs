using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>How strongly a row is locked, as PostgreSQL has it (059).</summary>
internal enum RowLockStrength
{
    Update,
    NoKeyUpdate,
    Share,
    KeyShare,
}

/// <summary>What a lock does with a row that another transaction holds (059).</summary>
internal enum RowLockWait
{
    Waits,
    SkipLocked,
    NoWait,
}

/// <summary><c>for update</c>, or another strength, with what follows it (059).</summary>
/// <param name="Strength">How strongly the rows are locked.</param>
/// <param name="Of">The rows that <c>of</c> names; empty for the row of <c>from</c>.</param>
/// <param name="Wait">What happens with a row that is held.</param>
/// <param name="Written">The words of the strength, as <c>for update</c>.</param>
/// <param name="Location">Where <c>for</c> is written.</param>
internal sealed record LockClause(
    RowLockStrength Strength,
    EquatableArray<NameSegment> Of,
    RowLockWait Wait,
    string Written,
    LocationInfo Location
);
