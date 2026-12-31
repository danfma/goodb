using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Expectations;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// The queries that are the source of another one (098): <c>from e in (…) also (…)</c>. <c>also</c> is a word only after
/// one of them, so it is not reserved.
/// </summary>
internal sealed partial class UnitParser
{
    private const string AlsoWord = "also";

    // Whether the query in parentheses that is read next may select 'null', as one of several that are a source does.
    private bool _nextSelectsNull;

    // The same, of the query being read.
    private bool _selectsNull;

    // How many queries are the source of others so far in the unit, those of a name counted at each use of it.
    private int _sourceQueries;

    // How many of the parentheses being read are, from the outermost in, those of the source of the query.
    private int _sourceParentheses;

    // Whether the block about to be read is that of a query that is a source.
    private bool _isSourceQuery;

    private bool IsBeforeFrom => _sourceParentheses == 1 && _parentheses == 0;

    // The queries that a 'let' names before the main 'from', and nothing else.
    private List<LetClause>? ParseNamedQueries()
    {
        var body = new BlockBody();

        while (IsKeyword("let"))
        {
            var value = PeekAt(3);
            _sourceParentheses = 1;
            var isRead = ParseLet(body);
            _sourceParentheses = 0;

            if (!isRead)
            {
                return null;
            }

            if (((LetClause)body.Clauses.Last()).Value.Unwrapped is SubqueryExpression)
            {
                continue;
            }

            _diagnostics.Add(
                Located(
                    DiagnosticDescriptors.SyntaxError,
                    value,
                    "a 'let' before 'from' only names a query in parentheses; write any other 'let' after 'from'"
                )
            );

            return null;
        }

        return [.. body.Clauses.Cast<LetClause>()];
    }

    // Whether a 'from' follows the 'let's that start here, which are then of a query that has one.
    private bool FromFollowsLets()
    {
        var depth = 0;

        for (var i = _pos; _tokens[i].Kind != TokenKind.EndOfFile; i++)
        {
            switch (_tokens[i].Kind)
            {
                case TokenKind.LeftParen or TokenKind.LeftBrace or TokenKind.LeftBracket:
                    depth++;
                    break;
                case TokenKind.RightParen or TokenKind.RightBrace or TokenKind.RightBracket:
                    depth--;

                    if (depth < 0)
                    {
                        return false;
                    }

                    break;
                case TokenKind.Identifier when depth == 0 && StartsFrom(i):
                    return true;
            }
        }

        return false;
    }

    private bool StartsFrom(int index) =>
        _tokens[index].Text == "from"
        && _tokens[index - 1].Kind != TokenKind.Dot
        && index + 2 < _tokens.Count
        && _tokens[index + 1].Kind == TokenKind.Identifier
        && _tokens[index + 2].Text == "in";

    // Whether the source that starts here is made of queries. In an aggregate, a 'let' of a query that selects rows or one
    // value is read as the collection that it is (087).
    private bool StartsSourceQueries(bool isAggregate) =>
        Current.Kind == TokenKind.LeftParen
        || (
            NamedQuery() is { } named
            && (!isAggregate || AlsoFollows() || named.Query.Query.Select.HasMembers)
        );

    // The query that the name here was given by a 'let'.
    private (SubqueryExpression Query, int SourceQueries)? NamedQuery() =>
        Current.Kind == TokenKind.Identifier
        && !IsQualifiedSource()
        && _names.Find(Current.Text) is { Query: { } query } let
            ? (query, let.SourceQueries)
            : null;

    // A 'let' may name what another one names: that one, as it is where the 'let' is written.
    private ScopedName? AnotherNameIn(Expression value) =>
        value.Unwrapped is NameExpression { Segments.Count: 1 } name
        && _names.Find(name.Segments[0].Text) is { Origin: NameOrigin.Let } found
            ? found
            : null;

    private bool AlsoFollows() =>
        Peek() is { Kind: TokenKind.Identifier, Text: AlsoWord }
        && PeekAt(2).Kind is TokenKind.LeftParen or TokenKind.Identifier or TokenKind.Cursor;

    // queries := query ('also' query)* ; query := '(' block ')' | the name of one
    private List<SubqueryExpression>? ParseSourceQueries()
    {
        var queries = new List<SubqueryExpression>();

        while (true)
        {
            if (ParseSourceQuery() is not { } query)
            {
                return null;
            }

            queries.Add(query);
            ExpectAtCursor(AlsoWord);

            if (!IsKeyword(AlsoWord))
            {
                return queries;
            }

            if (queries.Count == QueryLimits.MaxSourceQueries)
            {
                Error($"at most {QueryLimits.MaxSourceQueries} queries are joined with 'also'");

                return null;
            }

            _pos++;

            CursorHere?.Takes(
                new ExpectedSource(_cursor!.CurrentScope, IsNested: false) { IsOfQueries = true }
            );
        }
    }

    private SubqueryExpression? ParseSourceQuery()
    {
        var named = NamedQuery();

        if (!CountSourceQueries(1 + (named?.SourceQueries ?? 0)))
        {
            return null;
        }

        if (named is var (query, _))
        {
            return ByTheNameHere(query);
        }

        if (Current.Kind == TokenKind.LeftParen)
        {
            return ParseQueryInParentheses();
        }

        Error(
            $"expected a query in parentheses, or the name that a 'let' gave to one, but found '{Describe(Current)}'"
        );

        return null;
    }

    private bool CountSourceQueries(int more)
    {
        _sourceQueries += more;

        if (_sourceQueries <= QueryLimits.MaxSourceQueriesOfUnit)
        {
            return true;
        }

        Error(
            $"at most {QueryLimits.MaxSourceQueriesOfUnit} queries are the source of others in one unit, and those of a name count wherever it is a source"
        );

        return false;
    }

    private SubqueryExpression ByTheNameHere(SubqueryExpression query)
    {
        _said?.Use(Current, _names);
        var name = new NameSegment(Current.Text, LocationOf(Current));
        _pos++;

        return query with
        {
            ReadBy = new NameExpression(new EquatableArray<NameSegment>([name]), name.Location),
        };
    }

    private SubqueryExpression? ParseQueryInParentheses()
    {
        var open = Current;
        var isOfTheQuery = _sourceParentheses == _parentheses;

        if (isOfTheQuery)
        {
            _sourceParentheses++;
        }

        _nextSelectsNull = true;
        _isSourceQuery = true;
        var (query, position) = ParseSubquery(_pos + 1, _nesting, SubqueryRole.Parenthesized);
        _nextSelectsNull = false;
        _isSourceQuery = false;
        _pos = position;

        if (isOfTheQuery)
        {
            _sourceParentheses--;
        }

        if (query is null)
        {
            return null;
        }

        var close = Current;

        return Expect(TokenKind.RightParen, "')' to close the query")
            ? new SubqueryExpression(query, TokenLocation.Between(_filePath, open, close))
            {
                OwnsGuards = isOfTheQuery,
            }
            : null;
    }

    // 'null' as the value of a member, where the queries beside this one give it a type.
    private NullExpression? ParseNullMember() =>
        _selectsNull && IsKeyword("null") && ValueEnd.IsAfter(_tokens, _pos)
            ? new NullExpression(TakeLocation())
            : null;

    private LocationInfo TakeLocation()
    {
        var location = LocationOf(Current);
        _pos++;

        return location;
    }
}
