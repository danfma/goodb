using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>Reads <c>one</c> after <c>select</c> and <c>returning</c>, which asks for one row at most (114).</summary>
internal sealed partial class UnitParser
{
    private const string OneWord = "one";

    // 'one' is a word here alone, and a row, a 'let' or a parameter may have the name: what 'select one.id' says is said of
    // it as before. Returns false after reporting a text that is of both.
    private bool TakeOneOfSelect(string alias, out LocationInfo? one) =>
        TakeOne(alias, clause: "select", takesShape: true, out one);

    private bool TakeOneOfReturning(string alias, out LocationInfo? one) =>
        TakeOne(alias, clause: "returning", takesShape: false, out one);

    private bool TakeOne(string alias, string clause, bool takesShape, out LocationInfo? one)
    {
        one = null;

        if (!IsKeyword(OneWord))
        {
            return true;
        }

        if (!IsOneNamed(alias))
        {
            if (StartsWhatOneTakes() && !IsCallOfOne())
            {
                one = Take();
            }

            return true;
        }

        var next = Peek();

        var isWord = next.Kind switch
        {
            TokenKind.Identifier => !FollowsValue(next.Text)
                && (takesShape || !EndsReturningWord(next)),
            TokenKind.LeftBrace => !takesShape || alias != OneWord,
            TokenKind.LeftParen => !IsCallOfOne(),
            TokenKind.Number
            or TokenKind.ExponentNumber
            or TokenKind.String
            or TokenKind.Bang
            or TokenKind.Cursor => true,
            _ => false,
        };

        if (isWord)
        {
            one = Take();

            return true;
        }

        var isAmbiguous =
            EndsSelectedName(next.Kind)
            || (!takesShape && (StartsNextCommand(next) || IsOrderByAt(next)));

        return !isAmbiguous || RefuseOneOfTwoReadings(clause, alias);
    }

    private bool EndsReturningWord(Token next) =>
        StartsNextCommand(next)
        || IsOrderByAt(next)
        || next.Text == "else"
        || (next.Text == "on" && PeekAt(2) is { Kind: TokenKind.Identifier, Text: "conflict" });

    private bool StartsNextCommand(Token next) =>
        ItemEnd.IsNewLine(Current, next)
        && (
            next.Text is "insert" or "update" or "delete" or RefreshWord or "with"
            || (
                next.Text == AtomicWord
                && PeekAt(2).Kind is TokenKind.LeftBrace or TokenKind.LeftParen
            )
        );

    private bool IsOrderByAt(Token next) =>
        next.Text == "order" && PeekAt(2) is { Kind: TokenKind.Identifier, Text: "by" };

    private LocationInfo Take()
    {
        var location = LocationOf(Current);
        _pos++;

        return location;
    }

    private bool IsOneNamed(string alias) =>
        alias == OneWord || _names.Find(OneWord) is not null || _parameterNames.Contains(OneWord);

    private bool IsCallOfOne() => Peek().Kind == TokenKind.LeftParen && _names.IsFunction(OneWord);

    // Anything but the rest of a path or of a computation, which would be of a name that nothing declares.
    private bool StartsWhatOneTakes() =>
        Peek().Kind
            is TokenKind.Identifier
                or TokenKind.LeftBrace
                or TokenKind.LeftParen
                or TokenKind.Number
                or TokenKind.ExponentNumber
                or TokenKind.String
                or TokenKind.Minus
                or TokenKind.Bang
                or TokenKind.Cursor
                or TokenKind.RightBrace
                or TokenKind.RightParen
                or TokenKind.EndOfFile;

    private static bool EndsSelectedName(TokenKind next) =>
        next
            is TokenKind.LeftBrace
                or TokenKind.RightBrace
                or TokenKind.RightParen
                or TokenKind.Semicolon
                or TokenKind.EndOfFile;

    // The words that go on with a value: 'one is null', 'one in (…)', 'one as Long'.
    private static bool FollowsValue(string word) =>
        word is "is" or "in" or "as" or "not" or "like" or "into";

    private bool RefuseOneOfTwoReadings(string clause, string alias)
    {
        _diagnostics.Add(
            Located(
                DiagnosticDescriptors.OneOfTwoReadings,
                Current,
                clause,
                alias == OneWord ? "row" : "value"
            )
        );

        return false;
    }

    private void RefuseOne(LocationInfo one, string reason) =>
        _diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.OneWithoutChoice,
                one,
                new EquatableArray<string>([reason])
            )
        );

    // Why the rows of the block are not the caller's to have as one, or null.
    private string? RefusalOfOne(bool isNested, bool isDistinct)
    {
        if (isDistinct)
        {
            return "one row is distinct already; leave 'distinct' out";
        }

        if (!isNested)
        {
            return _viewName is null
                ? null
                : "a view is a set of rows; say it in the query that reads the view";
        }

        return _isMemberQuery && _inQuery
            ? null
            : "what reads this query takes its rows; only a query in parentheses that a member of a 'select' holds, as 'last = (from …)', gives one row or none";
    }

    private static string WhyInsertHasNoOne(ConflictClause? conflict, RowsFromList? rows) =>
        rows is not null ? "an 'insert' from a list gives a row for each item"
        : conflict is { IsFromUpdate: true } ? "an 'update … matched by' writes one row"
        : "an 'insert' writes one row";
}
