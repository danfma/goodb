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

    // Whether the block about to be read is that of a query that is a source.
    private bool _isSourceQuery;

    // The queries that a 'let' names before the main 'from', and nothing else.
    private List<LetClause>? ParseNamedQueries()
    {
        var body = new BlockBody();

        while (IsKeyword("let"))
        {
            var value = PeekAt(3);

            if (!ParseLet(body))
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

    // Whether the query that a 'let' names here is a source further on, where the name is in scope. One that is not
    // written yet is not known, and neither is one of another name for it. Only what an editor offers asks for it: where
    // the unit ends is a guess while it lacks a bracket, and nothing is refused for it.
    private bool IsSourceAhead(string name)
    {
        var depth = 0;

        for (var i = _pos; _tokens[i].Kind != TokenKind.EndOfFile && !StartsUnit(i); i++)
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
                case TokenKind.Identifier when IsSource(i, name):
                    return true;
            }
        }

        return false;
    }

    // The header of what has a query, as far as 'query where (b.id > 0)' and 'view select { b.id }', names before a clause,
    // do not go. 'StartsDeclaration' takes the first of them for one, which is enough where a unit has an error.
    private bool StartsUnit(int index)
    {
        Token At(int offset) => _tokens[System.Math.Min(index + offset, _tokens.Count - 1)];

        if (At(0).Kind != TokenKind.Identifier || At(1).Kind != TokenKind.Identifier)
        {
            return false;
        }

        return At(0).Text switch
        {
            "query" or "mutation" => At(2).Kind == TokenKind.LeftParen
                && (At(3).Kind == TokenKind.RightParen || At(4).Kind == TokenKind.Colon),
            ViewWord => At(2).Kind == TokenKind.LeftBrace && At(1).Text != "select",
            _ => false,
        };
    }

    private bool IsSource(int index, string name) =>
        StartsFrom(index)
            ? IsNameAlone(index + 3, name)
            : IsAlso(index) && IsNameAlone(index + 1, name);

    private bool IsAlso(int index) =>
        _tokens[index].Text == AlsoWord
        && _tokens[index - 1].Kind is TokenKind.RightParen or TokenKind.Identifier;

    // The name, and not the module of a longer one.
    private bool IsNameAlone(int index, string name) =>
        index + 1 < _tokens.Count
        && _tokens[index] is { Kind: TokenKind.Identifier } token
        && token.Text == name
        && _tokens[index + 1].Kind != TokenKind.Dot;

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
        _nextSelectsNull = true;
        _isSourceQuery = true;
        var (query, position) = ParseSubquery(_pos + 1, _nesting, SubqueryRole.Parenthesized);
        _nextSelectsNull = false;
        _isSourceQuery = false;
        _pos = position;

        if (query is null)
        {
            return null;
        }

        var close = Current;

        return Expect(TokenKind.RightParen, "')' to close the query")
            ? new SubqueryExpression(query, TokenLocation.Between(_filePath, open, close))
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
