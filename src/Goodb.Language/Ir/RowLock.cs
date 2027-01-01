using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Ir;

/// <summary>One of the row locks that end a SELECT (059, 121).</summary>
/// <param name="Purpose">What the rows are locked for.</param>
/// <param name="Aliases">The aliases of the sources whose rows are locked; no others are.</param>
/// <param name="Wait">What happens with a row that is held.</param>
internal sealed record SqlRowLock(
    RowLockPurpose Purpose,
    EquatableArray<string> Aliases,
    RowLockWait Wait
);
