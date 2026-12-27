using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Hovers;

/// <summary>What a block <c>atomic</c> of a mode sends (070), as a hover says it.</summary>
internal static class AtomicModeTelling
{
    public static string Of(string? word) =>
        word == AtomicModeWords.Checkpoint
            ? "mode \"checkpoint\": a SAVEPOINT goes with the statements and is released after their answers were "
                + "read, or rolled back to when one fails; the transaction goes on. Without a transaction the mutation "
                + "is refused before anything is sent."
            : "mode \"transaction\": without a transaction, BEGIN goes with the statements and COMMIT after their "
                + "answers were read; in a transaction of the session, nothing more is sent; in one of the application, "
                + "a savepoint.";
}
