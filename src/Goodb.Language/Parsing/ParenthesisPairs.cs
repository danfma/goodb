using System.Collections.Generic;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// Caches matching <c>(</c> and <c>)</c> token offsets for one token list and <see cref="IStatementBoundary"/> so
/// repeated unclosed parentheses stay amortized O(N) across short-lived <see cref="TokenStream"/> instances (090).
/// </summary>
internal sealed class ParenthesisPairs
{
    private readonly IReadOnlyList<Token> _tokens;
    private readonly IStatementBoundary _boundary;
    private readonly Dictionary<int, int> _closing = [];
    private int _matchedFrom;
    private int _matchedTo;

    public ParenthesisPairs(IReadOnlyList<Token> tokens, IStatementBoundary boundary)
    {
        _tokens = tokens;
        _boundary = boundary;
    }

    /// <summary>Whether this cache is bound to <paramref name="tokens"/> and <paramref name="boundary"/>.</summary>
    public bool Matches(IReadOnlyList<Token> tokens, IStatementBoundary boundary) =>
        ReferenceEquals(_tokens, tokens) && ReferenceEquals(_boundary, boundary);

    /// <summary>
    /// Finds the index of the <c>)</c> closing the <c>(</c> at <paramref name="opening"/>, or returns
    /// <see langword="false"/> when the stretch ends before one.
    /// </summary>
    public bool TryGetClosing(int opening, out int closing)
    {
        if (opening < _matchedFrom || opening >= _matchedTo)
        {
            Match(opening);
        }

        return _closing.TryGetValue(opening, out closing);
    }

    // Where each '(' is closed, from `start` to where the declaration or body ends. A stretch is read once: a file of
    // many that never close would otherwise be read to the end of the stretch for each of them.
    private void Match(int start)
    {
        var open = new Stack<int>();
        var at = start;
        _closing.Clear();

        for (; at < _tokens.Count && !EndsStretch(_tokens[at].Kind); at++)
        {
            if (
                at > start
                && ItemEnd.IsNewLine(_tokens[at - 1], _tokens[at])
                && _boundary.StartsStatement(_tokens, at)
            )
            {
                break;
            }

            if (_tokens[at].Kind == TokenKind.LeftParen)
            {
                open.Push(at);
            }
            else if (_tokens[at].Kind == TokenKind.RightParen && open.Count > 0)
            {
                _closing[open.Pop()] = at;
            }
        }

        _matchedFrom = start;
        _matchedTo = at;
    }

    private static bool EndsStretch(TokenKind kind) =>
        kind
            is TokenKind.Semicolon
                or TokenKind.LeftBrace
                or TokenKind.RightBrace
                or TokenKind.EndOfFile;
}
