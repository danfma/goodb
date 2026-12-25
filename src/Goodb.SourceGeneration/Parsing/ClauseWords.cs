namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// The words that open or join a clause. Where a value is expected, one of them is the name of a value only when a
/// parameter of that name is declared, so that a missing value is reported instead of taking the word after it.
/// </summary>
internal static class ClauseWords
{
    public static bool Contains(string word) =>
        word
            is "where"
                or "let"
                or "join"
                or "left"
                or "order"
                or "in"
                or "when"
                or "skip"
                or "take"
                or "select"
                or "set"
                or "from"
                or "insert"
                or "update"
                or "delete"
                or "query"
                or "mutation"
                or "returning"
                or "with"
                or "and"
                or "or";
}
