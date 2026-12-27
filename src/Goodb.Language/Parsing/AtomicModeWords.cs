namespace Goodb.SourceGeneration.Parsing;

/// <summary>What <c>mode:</c> of a block <c>atomic</c> takes (070).</summary>
internal static class AtomicModeWords
{
    public const string Transaction = "transaction";

    public const string Checkpoint = "checkpoint";

    public static string WordOf(AtomicMode mode) =>
        mode == AtomicMode.Checkpoint ? Checkpoint : Transaction;

    /// <summary>The mode that a token writes, or null for anything else.</summary>
    public static AtomicMode? Of(Token token) =>
        token.Kind != TokenKind.String
            ? null
            : token.Text switch
            {
                Transaction => AtomicMode.Transaction,
                Checkpoint => AtomicMode.Checkpoint,
                _ => null,
            };
}
