using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Ir;

/// <summary>The row lock that ends a SELECT (059).</summary>
/// <param name="Strength">How strongly the rows are locked.</param>
/// <param name="Aliases">The aliases of the sources whose rows are locked; no others are.</param>
/// <param name="Wait">What happens with a row that is held.</param>
internal sealed record SqlRowLock(
    RowLockStrength Strength,
    EquatableArray<string> Aliases,
    RowLockWait Wait
);
