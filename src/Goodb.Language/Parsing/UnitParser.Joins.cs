using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Expectations;

namespace Goodb.SourceGeneration.Parsing;

// The joins of a query (026), of an entity or along a path (120).
internal sealed partial class UnitParser
{
    // join := ['left'] 'join' alias 'in' (Entity 'on' expression | row ('.' member)+ ['on' expression])
    private bool ParseJoin(BlockBody body)
    {
        var start = _pos;
        var isLeft = IsKeyword("left");
        _pos += isLeft ? 2 : 1;

        if (JoinedAlias() is not { } alias || JoinedSource(alias) is not { } source)
        {
            return false;
        }

        IntroduceJoined(alias, source, isLeft);

        if (source.Count > 1 && !IsKeyword("on"))
        {
            ExpectAtCursor("on");
            AddJoin(condition: null);

            return true;
        }

        if (!ExpectKeyword("on") || ParseJoinCondition() is not { } on)
        {
            return false;
        }

        AddJoin(on);

        return true;

        void AddJoin(JoinCondition? condition)
        {
            _said?.Covers(alias, _tokens[start], _tokens[_pos - 1]);

            body.Clauses.Add(
                new JoinClause(alias.Text, source, isLeft, condition, LocationOf(alias))
                {
                    IsOfAMigration = _isOfAMigration,
                }
            );
        }
    }

    // The new name and its 'in'; null after reporting what is there instead.
    private Token? JoinedAlias()
    {
        if (Current.Kind == TokenKind.Identifier && Peek().Kind == TokenKind.Cursor)
        {
            _cursor?.Takes(new ExpectedWords(["in"]));
        }

        if (
            Current.Kind != TokenKind.Identifier
            || Peek() is not { Kind: TokenKind.Identifier, Text: "in" }
        )
        {
            Error($"expected 'alias in Entity' after 'join' but found '{Describe(Current)}'");

            return null;
        }

        var alias = Current;
        RefuseReservedName(alias);
        CheckNewName(alias);
        _pos += 2;

        CursorHere?.Takes(
            new ExpectedSource(_cursor!.CurrentScope, IsNested: false) { IsJoined = true }
        );

        return alias;
    }

    private void IntroduceJoined(Token alias, EquatableArray<NameSegment> source, bool isLeft)
    {
        var isPath = source.Count > 1;

        _names.Introduce(
            new ScopedName(
                alias.Text,
                NameOrigin.Row,
                LocationOf(alias),
                isPath ? null : source[0].Text
            )
            {
                Over = isPath ? new NameExpression(source, source[0].Location) : null,
                MayHaveNoRow = isLeft,
            }
        );
    }

    // The entity alone, or the path; null after reporting why it is neither.
    private EquatableArray<NameSegment>? JoinedSource(Token alias)
    {
        if (Current.Kind != TokenKind.Identifier)
        {
            NotYetSupported("'join' takes an entity, or a reference or a collection of a row");

            return null;
        }

        if (Peek().Kind is TokenKind.Dot or TokenKind.QuestionDot && !IsQualifiedSource())
        {
            _said?.Declare(alias, NameKind.RowAlias);

            return JoinedPath();
        }

        if (SourceEntity() is not { } entity)
        {
            return null;
        }

        _said?.Declare(alias, NameKind.RowAlias);
        _said?.Describe(alias, entity.Text);
        _pos++;

        return new EquatableArray<NameSegment>([entity]);
    }

    private EquatableArray<NameSegment>? JoinedPath()
    {
        if (!_names.IsRow(Current.Text))
        {
            NotYetSupported(
                $"'join' follows a reference or a collection of a row that is read before it, and '{Current.Text}' is none"
            );

            return null;
        }

        _said?.Use(Current, _names);
        var path = new List<NameSegment> { new(Current.Text, LocationOf(Current)) };
        _pos++;

        while (
            Current.Kind is TokenKind.Dot or TokenKind.QuestionDot
            && Peek().Kind == TokenKind.Identifier
        )
        {
            var isConditional = Current.Kind == TokenKind.QuestionDot;
            _pos++;

            if (isConditional)
            {
                NotYetSupported(
                    $"the path of a 'join' is written with '.', also where there may be no row: '{_tokens[_pos - 2].Text}' finds none there; write '.{Current.Text}'"
                );

                return null;
            }

            path.Add(new NameSegment(Current.Text, LocationOf(Current)));
            _pos++;
        }

        if (Current.Kind is TokenKind.Dot or TokenKind.QuestionDot)
        {
            _pos++;

            if (IsAtCursor)
            {
                _cursor?.Takes(
                    new ExpectedMember(
                        _cursor.CurrentScope,
                        new NameExpression([.. path], path[0].Location)
                    )
                    {
                        IsOfJoin = true,
                    }
                );
            }

            Error(
                $"expected a reference or a collection after '.' but found '{Describe(Current)}'"
            );

            return null;
        }

        if (path.Count - 1 > ExpressionParser.MaxPathMembers)
        {
            Error(
                $"a member path has at most {ExpressionParser.MaxPathMembers} members after the alias"
            );

            return null;
        }

        return new EquatableArray<NameSegment>([.. path]);
    }

    private JoinCondition? ParseJoinCondition()
    {
        var first = _pos;

        if (ParseExpression() is not { } condition)
        {
            return null;
        }

        var last = _pos - 1;
        var span = TokenLocation.Between(_filePath, _tokens[first], _tokens[last]);

        return new JoinCondition(
            condition,
            TextBetween(first, last),
            [.. PartsBetween(first, last)],
            span
        );
    }

    // What the '&&' outside of any parentheses join. Parentheses around the whole are none of its parts.
    private IEnumerable<string> PartsBetween(int first, int last)
    {
        while (_tokens[first].Kind == TokenKind.LeftParen && ClosingOf(first, last) == last)
        {
            first++;
            last--;
        }

        var start = first;

        for (var i = first; i <= last; i++)
        {
            if (_tokens[i].Kind == TokenKind.AmpAmp)
            {
                yield return TextBetween(start, i - 1);

                start = i + 1;
            }
            else if (Opens(_tokens[i]))
            {
                i = ClosingOf(i, last);
            }
        }

        yield return TextBetween(start, last);
    }

    private int ClosingOf(int open, int last)
    {
        var depth = 0;

        for (var i = open; i <= last; i++)
        {
            depth +=
                Opens(_tokens[i]) ? 1
                : Closes(_tokens[i]) ? -1
                : 0;

            if (depth == 0)
            {
                return i;
            }
        }

        return last;
    }

    private static bool Opens(Token token) =>
        token.Kind is TokenKind.LeftParen or TokenKind.LeftBracket or TokenKind.LeftBrace;

    private static bool Closes(Token token) =>
        token.Kind is TokenKind.RightParen or TokenKind.RightBracket or TokenKind.RightBrace;
}
