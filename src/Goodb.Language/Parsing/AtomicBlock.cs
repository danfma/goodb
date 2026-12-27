namespace Goodb.SourceGeneration.Parsing;

/// <summary>How a block <c>atomic</c> (070) keeps its commands all or nothing.</summary>
internal enum AtomicMode
{
    /// <summary>The transaction of the caller, or one of its own.</summary>
    Transaction,

    /// <summary>A savepoint in the transaction of the caller, which goes on when the block fails.</summary>
    Checkpoint,
}

/// <summary>A block <c>atomic</c> of a mutation.</summary>
/// <param name="Ordinal">Which block of its mutation it is, from zero, which tells two alike apart.</param>
/// <param name="Mode">How it keeps its commands together.</param>
internal sealed record AtomicBlock(int Ordinal, AtomicMode Mode);
