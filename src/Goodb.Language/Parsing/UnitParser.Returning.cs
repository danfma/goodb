using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Expectations;

namespace Goodb.SourceGeneration.Parsing;

internal sealed partial class UnitParser
{
    // How a value that the row does not hold is written at the cursor, or null where a member or the row may be.
    // 'name = value' is of a 'select': the row has no such member to read through its alias (#370).
    private string? RefusedValueHere() =>
        IsAtNamedValue() ? $"{Current.Text} = …" : ComputedValueHere();

    // A member of the row, or what the row holds of one that it refers to, as 'o.shop.id'.
    private SelectedMember? ParseReturnedMember(string alias)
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

        if (
            ParseExpression(place: new ExpressionPlace { ReadsTheRowAlone = true })
            is not NameExpression path
        )
        {
            return null;
        }

        if (row.Text != alias)
        {
            _diagnostics.Add(
                Located(DiagnosticDescriptors.UndeclaredAlias, row, row.Text, string.Empty)
            );

            return null;
        }

        var last = path.Segments[path.Segments.Count - 1];

        return new SelectedMember(last.Text, last.Location) { Path = path.NamedByItself() };
    }

    private bool IsAtNamedValue() =>
        Current.Kind == TokenKind.Identifier && Peek().Kind == TokenKind.Equals;

    // It is refused where the entity is known, since what is said of it names the key (#384). Where the value cannot be read
    // either, it is refused here and alone: it has no place, whatever it is. A completion offers nothing in it.
    private RefusedValue? ParseRefusedValue(string written)
    {
        var refused = new RefusedValue(written, LocationOf(Current));
        var said = _diagnostics.Count;

        if (IsAtNamedValue())
        {
            _pos += 2;
        }

        if (_cursor is null && ParseExpression() is not null && _diagnostics.Count == said)
        {
            return refused;
        }

        _diagnostics.RemoveRange(said, _diagnostics.Count - said);
        _diagnostics.Add(refused.Refusal());

        return null;
    }

    // How the value at the cursor starts, or null where it may be a member or the row.
    private string? ComputedValueHere()
    {
        if (Current.Kind != TokenKind.Identifier)
        {
            return Current.Kind switch
            {
                TokenKind.Minus or TokenKind.Bang => $"{Current.Text}…",
                TokenKind.LeftParen => "(…)",
                TokenKind.Number or TokenKind.ExponentNumber => Current.Text,
                TokenKind.String => $"\"{Current.Text}\"",
                _ => null,
            };
        }

        if (Current.Text is "true" or "false" or "null")
        {
            return Current.Text;
        }

        var end = EndOfPath(_pos);
        var path = string.Concat(_tokens.GetRange(_pos, end - _pos).ConvertAll(x => x.Text));
        var next = _tokens[end];

        var isOnItsLine = !ItemEnd.IsNewLine(_tokens[end - 1], next);

        return next.Kind == TokenKind.LeftParen && isOnItsLine ? $"{path}(…)"
            : next.Kind == TokenKind.LeftBracket && isOnItsLine ? $"{path}[…]"
            : IsOperatorAfterMember(end) ? $"{path} {next.Text} …"
            : null;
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
