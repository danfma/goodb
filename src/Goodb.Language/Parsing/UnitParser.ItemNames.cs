using System.Collections.Generic;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// The names that the other items of a list give, for a completion inside one of them. A build never asks.
/// </summary>
internal sealed partial class UnitParser
{
    /// <summary>
    /// The names of the items from the current token on, up to where the list ends: what stands before <c>=</c>, and the
    /// last part of a path that has none. The item of the cursor gives none.
    /// </summary>
    private HashSet<string>? NamesOfItems()
    {
        if (_cursor is null)
        {
            return null;
        }

        var names = new HashSet<string>(System.StringComparer.Ordinal);
        var depth = 0;

        for (var i = _pos; _tokens[i].Kind != TokenKind.EndOfFile; i++)
        {
            switch (_tokens[i].Kind)
            {
                case TokenKind.LeftBrace or TokenKind.LeftParen or TokenKind.LeftBracket:
                    depth++;
                    break;
                case TokenKind.RightBrace or TokenKind.RightParen or TokenKind.RightBracket:
                    depth--;

                    if (depth < 0)
                    {
                        return names;
                    }

                    break;
                case TokenKind.Identifier when depth == 0:
                    if (i > _pos && _tokens[i].Text == "into")
                    {
                        return names;
                    }

                    if (i == _pos || StartsItem(i))
                    {
                        AddNameOfItem(i, names);
                    }

                    break;
            }
        }

        return names;
    }

    // A new line ends an item (090) after what may end a value, and goes on with it after an operator.
    private bool StartsItem(int index) =>
        _tokens[index - 1].Kind is TokenKind.Comma or TokenKind.Semicolon
        || (
            ItemEnd.IsNewLine(_tokens[index - 1], _tokens[index]) && MayEndValue(_tokens[index - 1])
        );

    private static bool MayEndValue(Token token) =>
        token.Kind
            is TokenKind.String
                or TokenKind.Number
                or TokenKind.Parameter
                or TokenKind.Cursor
                or TokenKind.RightParen
                or TokenKind.RightBrace
                or TokenKind.RightBracket
        || token
            is { Kind: TokenKind.Identifier, Text: not ("is" or "in" or "not" or "like" or "as") };

    private void AddNameOfItem(int index, HashSet<string> names)
    {
        var last = index;

        while (
            _tokens[last + 1].Kind is TokenKind.Dot or TokenKind.QuestionDot
            && _tokens[last + 2].Kind == TokenKind.Identifier
        )
        {
            last += 2;
        }

        if (_tokens[last + 1].Kind is not (TokenKind.Dot or TokenKind.QuestionDot))
        {
            names.Add(_tokens[last].Text);
        }
    }
}
