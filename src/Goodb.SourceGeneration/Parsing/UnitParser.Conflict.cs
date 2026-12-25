using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing;

// 023: 'on conflict (…) update { … } | ignore', and what is written like it and not supported.
internal sealed partial class UnitParser
{
    private bool IsOnConflict() => IsKeyword("on") && Peek().Text == "conflict";

    // conflict := 'on' 'conflict' '(' member (',' member)* ')' ('update' block | 'ignore')
    // Returns null after reporting why the clause cannot be read; the rest of the mutation is then skipped.
    private ConflictClause? ParseConflict(string alias)
    {
        var clause = ReadConflict(alias);

        if (clause is null)
        {
            SkipMutation();
        }

        return clause;
    }

    private ConflictClause? ReadConflict(string alias)
    {
        var location = LocationOf(Current);
        _pos += 2; // 'on' 'conflict'

        if (ParseConflictKey(alias) is not { } key || RefuseCondition())
        {
            return null;
        }

        var assignments = new List<Assignment>();
        var isIgnore = ConsumeKeyword("ignore");

        if (!isIgnore && !ParseConflictUpdate(alias, assignments))
        {
            return null;
        }

        return RefuseCondition()
            ? null
            : new ConflictClause(
                new EquatableArray<string>([.. key]),
                isIgnore,
                new EquatableArray<Assignment>([.. assignments]),
                location
            );
    }

    private List<string>? ParseConflictKey(string alias)
    {
        if (!Expect(TokenKind.LeftParen, "'(' to open the conflict key"))
        {
            return null;
        }

        var key = new List<string>();

        while (Current.Kind is not (TokenKind.RightParen or TokenKind.EndOfFile))
        {
            if (ParseMemberRef(alias) is not { } member)
            {
                return null;
            }

            key.Add(member);
            ConsumeToken(TokenKind.Comma);
        }

        return Expect(TokenKind.RightParen, "')' to close the conflict key") ? key : null;
    }

    private bool ParseConflictUpdate(string alias, List<Assignment> assignments)
    {
        if (!ConsumeKeyword("update"))
        {
            Error($"expected 'update' or 'ignore' but found '{Describe(Current)}'");
            return false;
        }

        if (RefuseCondition())
        {
            return false;
        }

        var start = _pos;
        var reported = _diagnostics.Count;
        ParseAssignmentBlock(alias, assignments);

        // A block that could not be read leaves the parser inside it.
        return _diagnostics.Count == reported && !RefusePreviousRow(alias, start, _pos);
    }

    private bool RefuseCondition()
    {
        if (!IsKeyword("where") && !IsKeyword("when"))
        {
            return false;
        }

        Unsupported("a condition on the update of 'on conflict' is not supported");

        return true;
    }

    // The row that 'old' would name is the one the database holds before the update.
    private bool RefusePreviousRow(string alias, int start, int end)
    {
        // Unless the mutation itself gives the name a meaning.
        var isDeclared = alias == "old" || _bindingNames.Contains("old");

        for (var i = start; i < end && !isDeclared; i++)
        {
            var isName = _tokens[i] is { Kind: TokenKind.Identifier, Text: "old" };

            if (isName && _tokens[i - 1].Kind != TokenKind.Dot)
            {
                Unsupported(
                    _tokens[i],
                    "the previous row ('old') is not available; a member of the row is its stored value"
                );

                return true;
            }
        }

        return false;
    }

    // Looks ahead over 'returning old', 'returning old.x' and 'returning { old.x }'.
    private bool RefusePreviousRowReturned(string alias)
    {
        var end = _pos + 1;

        if (Current.Kind == TokenKind.LeftBrace)
        {
            while (
                end < _tokens.Count - 1
                && _tokens[end].Kind is not (TokenKind.RightBrace or TokenKind.EndOfFile)
            )
            {
                end++;
            }
        }

        return RefusePreviousRow(alias, _pos, end);
    }

    // An insert writes one row; these are the ways one would write several.
    private bool RefuseManyRows()
    {
        var isMany =
            Current.Kind is TokenKind.LeftBracket
            || IsKeyword("in")
            || IsKeyword("from")
            || IsKeyword("values")
            || Current.Kind == TokenKind.LeftBrace
            || (Current.Kind == TokenKind.Comma && Peek().Kind == TokenKind.LeftBrace);

        if (isMany)
        {
            Unsupported("inserting many rows is not supported; an insert writes one row");
        }

        return isMany;
    }

    private void Unsupported(string message) => Unsupported(Current, message);

    // Recovery then starts at the end of the mutation, so that the rest of it is not reported as well.
    private void Unsupported(Token token, string message)
    {
        _diagnostics.Add(Located(DiagnosticDescriptors.UnsupportedUpsert, token, message));
        SkipMutation();
    }

    private void SkipMutation()
    {
        var depth = 0;

        for (_pos = _bodyStart; Current.Kind != TokenKind.EndOfFile; _pos++)
        {
            depth += Current.Kind switch
            {
                TokenKind.LeftBrace => 1,
                TokenKind.RightBrace => -1,
                _ => 0,
            };

            if (depth == 0)
            {
                return;
            }
        }
    }
}
