using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>What a row is locked for (121), from the strongest lock of PostgreSQL to the weakest.</summary>
internal enum RowLockPurpose
{
    /// <summary><c>FOR UPDATE</c>: the lock that a <c>delete</c> takes.</summary>
    Delete,

    /// <summary><c>FOR NO KEY UPDATE</c>: the lock that an <c>update</c> takes.</summary>
    Update,

    /// <summary><c>FOR SHARE</c>: what was read stays as it is.</summary>
    Read,

    /// <summary><c>FOR KEY SHARE</c>: the lock that the insert of a row that refers to it takes.</summary>
    Keep,
}

/// <summary>What a lock does with a row that another transaction holds (059).</summary>
internal enum RowLockWait
{
    Waits,
    SkipLocked,
    NoWait,
}

/// <summary><c>lock j.owner to keep skip locked</c>: one row, what it is locked for and how it waits (121).</summary>
/// <param name="Row">The row of <c>from</c> or of a <c>join</c>, then the references that lead to the one that is locked.</param>
/// <param name="Purpose">What it is locked for.</param>
/// <param name="Wait">What happens with a row that is held.</param>
/// <param name="Written">The clause without its wait, as <c>lock j.owner to keep</c>.</param>
/// <param name="Location">Where <c>lock</c> is written.</param>
internal sealed record LockClause(
    EquatableArray<NameSegment> Row,
    RowLockPurpose Purpose,
    RowLockWait Wait,
    string Written,
    LocationInfo Location
)
{
    /// <summary>The row as it is written, as <c>j.owner</c>.</summary>
    public string Path => string.Join(".", Row.Select(x => x.Text));
}
