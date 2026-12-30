using System;
using System.Collections.Generic;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// Caches matching <c>(</c> and <c>)</c> token offsets across a stretch of tokens so repeated unclosed parentheses
/// stay amortized O(N) across short-lived <see cref="TokenStream"/> instances (090).
/// </summary>
internal sealed class ParenthesisPairs
{
    private readonly Dictionary<int, int> _closing = [];
    private int _matchedFrom;
    private int _matchedTo;

    /// <summary>
    /// Finds the index of the <c>)</c> closing the <c>(</c> at <paramref name="opening"/>, or returns
    /// <see langword="false"/> when the stretch ends before one.
    /// </summary>
    public bool TryGetClosing(
        IReadOnlyList<Token> tokens,
        int opening,
        Func<int, bool> stopsAtLineStart,
        out int closing
    )
    {
        if (opening < _matchedFrom || opening >= _matchedTo)
        {
            Match(tokens, opening, stopsAtLineStart);
        }

        return _closing.TryGetValue(opening, out closing);
    }

    // Where each '(' is closed, from `start` to where the declaration or body ends. A stretch is read once: a file of
    // many that never close would otherwise be read to the end of the stretch for each of them.
    private void Match(IReadOnlyList<Token> tokens, int start, Func<int, bool> stopsAtLineStart)
    {
        var open = new Stack<int>();
        var at = start;
        _closing.Clear();

        for (; at < tokens.Count && !EndsStretch(tokens[at].Kind); at++)
        {
            if (at > start && ItemEnd.IsNewLine(tokens[at - 1], tokens[at]) && stopsAtLineStart(at))
            {
                break;
            }

            if (tokens[at].Kind == TokenKind.LeftParen)
            {
                open.Push(at);
            }
            else if (tokens[at].Kind == TokenKind.RightParen && open.Count > 0)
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
