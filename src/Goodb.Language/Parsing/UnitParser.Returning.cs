using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Expectations;

namespace Goodb.SourceGeneration.Parsing;

internal sealed partial class UnitParser
{
    private const string ComputedMemberIsNamed = "a computed member is named, as in 'total = …'";

    private static ExpressionPlace OfTheWrittenRow => new() { ReadsTheRowAlone = true };

    // A member of the list: 'name = value', or a path, which is named by its last part. Any other value has to have a name, as
    // in a 'select'.
    private SelectedMember? ParseReturnedItem(string alias)
    {
        var start = Current;

        if (IsAtNamedValue())
        {
            _said?.Declare(start, NameKind.ResultMember);
            _pos += 2;

            return ParseExpression(place: OfTheWrittenRow) is { } named
                ? new SelectedMember(start.Text, LocationOf(start))
                {
                    Value = named,
                    IsNamed = true,
                }
                : null;
        }

        if (!IsAtComputedValue())
        {
            return ParseReturnedMember(alias, isInList: true);
        }

        if (ParseExpression(place: OfTheWrittenRow) is not null)
        {
            _diagnostics.Add(
                Located(DiagnosticDescriptors.SyntaxError, start, ComputedMemberIsNamed)
            );
        }

        return null;
    }

    private SelectedMember? ParseComputedValueAlone()
    {
        var location = LocationOf(Current);

        return ParseExpression(place: OfTheWrittenRow) is { } value
            ? new SelectedMember(QueryModel.OneValueName, location) { Value = value }
            : null;
    }

    // A member of the row, or what the row holds of one that it refers to, as 'o.shop.id'.
    private SelectedMember? ParseReturnedMember(string alias, bool isInList)
    {
        var goesOn =
            Current.Kind == TokenKind.Identifier
            && EndOfPath(_pos) is var end
            && (end > _pos + 3 || (end == _pos + 3 && _tokens[end].Kind == TokenKind.Dot));

        if (!goesOn)
        {
            return ParseSelectedMember(alias);
        }

        var row = Current;

        if (ParseExpression(place: OfTheWrittenRow) is not { } parsed)
        {
            return null;
        }

        if (parsed is not NameExpression path)
        {
            if (isInList)
            {
                _diagnostics.Add(
                    Located(DiagnosticDescriptors.SyntaxError, row, ComputedMemberIsNamed)
                );

                return null;
            }

            return new SelectedMember(QueryModel.OneValueName, LocationOf(row)) { Value = parsed };
        }

        if (row.Text != alias)
        {
            _diagnostics.Add(
                Located(DiagnosticDescriptors.UndeclaredAlias, row, row.Text, string.Empty)
            );

            return null;
        }

        var last = path.Segments[path.Segments.Count - 1];

        return new SelectedMember(last.Text, last.Location) { Value = path.NamedByItself() };
    }

    // 'session.tenant_id', 'module.session.tenant_id', a parameter or a member of a record.
    private bool IsAtValueOfTheCaller(string alias) =>
        Current.Kind == TokenKind.Identifier
        && Current.Text != alias
        && (
            _parameterNames.Contains(Current.Text)
            || (Current.Text == SessionExpression.Library && Peek().Kind == TokenKind.Dot)
            || (
                !IsNameOfTheCommand(Current.Text)
                && _names.Find(Current.Text) is null
                && Peek().Kind == TokenKind.Dot
                && PeekAt(2) is { Kind: TokenKind.Identifier, Text: SessionExpression.Library }
                && PeekAt(3).Kind == TokenKind.Dot
            )
        );

    private bool IsAtNamedValue() =>
        Current.Kind == TokenKind.Identifier && Peek().Kind == TokenKind.Equals;

    // Whether what is at the cursor is more than the row or a path of it.
    private bool IsAtComputedValue()
    {
        if (Current.Kind != TokenKind.Identifier)
        {
            return Current.Kind
                is TokenKind.Minus
                    or TokenKind.Bang
                    or TokenKind.LeftParen
                    or TokenKind.Number
                    or TokenKind.ExponentNumber
                    or TokenKind.String;
        }

        if (Current.Text is "true" or "false" or "null")
        {
            return true;
        }

        var end = EndOfPath(_pos);

        return IsOperatorAfterMember(end)
            || (
                _tokens[end].Kind is TokenKind.LeftParen or TokenKind.LeftBracket
                && !ItemEnd.IsNewLine(_tokens[end - 1], _tokens[end])
            );
    }

    // The token after 'a.b.c', 'a?.b' or 'std::f'.
    private int EndOfPath(int start)
    {
        var end = start + 1;

        while (
            end + 1 < _tokens.Count
            && _tokens[end].Kind is TokenKind.Dot or TokenKind.QuestionDot or TokenKind.DoubleColon
            && _tokens[end + 1].Kind == TokenKind.Identifier
        )
        {
            end += 2;
        }

        return end;
    }

    // No command starts with an operator, so one on the next line goes on with the value. A word may start one there.
    private bool IsOperatorAfterMember(int position) =>
        _tokens[position].Kind
            is TokenKind.Plus
                or TokenKind.Minus
                or TokenKind.Star
                or TokenKind.Slash
                or TokenKind.Percent
                or TokenKind.Question
                or TokenKind.QuestionQuestion
                or TokenKind.EqualEqual
                or TokenKind.BangEqual
                or TokenKind.LeftAngle
                or TokenKind.RightAngle
                or TokenKind.LessEqual
                or TokenKind.GreaterEqual
                or TokenKind.AmpAmp
                or TokenKind.PipePipe
        || (
            _tokens[position].Kind == TokenKind.Identifier
            && IsWordOperator(_tokens[position].Text)
            && !ItemEnd.IsNewLine(_tokens[position - 1], _tokens[position])
        );

    private static bool IsWordOperator(string word) =>
        word is "as" or "is" or "in" or "not" or "like" or "and" or "or";
}
