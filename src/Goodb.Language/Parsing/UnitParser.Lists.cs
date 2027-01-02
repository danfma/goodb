using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Expectations;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// <c>A also B</c> (128): a query that gives the rows of several. It is read as the source of a query that nobody wrote,
/// which selects each row as it is, so what plans a source of several queries (098) plans it.
/// </summary>
internal sealed partial class UnitParser
{
    private const string ListedWithoutSelect =
        "each query that 'also' joins ends with its own 'select', as in 'from p in Payment select { p.id } also from r in Refund select { r.id }'";

    // What the row of a list is called where nobody gave it a name, which is none that somebody would.
    private const string RowOfList = "__list";

    // Where the query that is read next is one of a list, and has no parentheses of its own.
    private ListedIn _listed;

    // The parentheses of the former lists read so far in the unit, by their places: those that the new text leaves out, and
    // the first and the last token of each list, which it puts them around.
    private readonly HashSet<int> _formerParentheses = [];
    private readonly List<(int First, int Last)> _formerLists = [];

    /// <summary>What holds the queries of a list.</summary>
    private enum ListedIn
    {
        None,

        /// <summary>The body of a view or of a query.</summary>
        Body,

        /// <summary>The parentheses of a query or of an aggregate function.</summary>
        Parentheses,
    }

    // Whether several queries start here. The first one is read in another way than one alone is, so it is asked before.
    private bool StartsList(int position)
    {
        if (!StartsListed(position))
        {
            return false;
        }

        if (!StartsWrittenQuery(position))
        {
            return IsAlso(position + 1);
        }

        var depth = 0;
        var selected = int.MaxValue;

        for (var i = position; _tokens[i].Kind != TokenKind.EndOfFile; i++)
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
                case TokenKind.Identifier when depth == 0 && _tokens[i - 1].Kind != TokenKind.Dot:
                    if (_tokens[i].Text == "select")
                    {
                        selected = System.Math.Min(selected, i);
                    }
                    else if (
                        i > selected
                        && !IsSelectedName(i, selected)
                        && IsAlso(i)
                        && MayFollowAlso(i + 1)
                    )
                    {
                        return true;
                    }

                    break;
            }
        }

        return false;
    }

    // The first name after 'select', 'select distinct' or 'select one' is that of a row, which may be 'also'.
    private bool IsSelectedName(int position, int select)
    {
        var first = select + 1;

        while (first < position && _tokens[first].Text is "distinct" or "one")
        {
            first++;
        }

        return first == position;
    }

    private bool StartsListed(int position) =>
        StartsWrittenQuery(position)
        || _tokens[position].Kind == TokenKind.Cursor
        || _tokens[position].Kind == TokenKind.Identifier
            && _names.Find(_tokens[position].Text) is { Query: not null };

    private bool StartsWrittenQuery(int position) =>
        StartsFrom(position)
        || _tokens[position] is { Kind: TokenKind.Identifier, Text: "let" }
            && _tokens[position + 1].Kind == TokenKind.Identifier;

    // What is no query is refused once the list is read.
    private bool MayFollowAlso(int position) =>
        _tokens[position].Kind
            is TokenKind.Identifier
                or TokenKind.LeftParen
                or TokenKind.RightParen
                or TokenKind.RightBrace
                or TokenKind.Cursor
                or TokenKind.EndOfFile;

    private bool EndsListed(ListedIn listed) =>
        listed != ListedIn.None
        && (
            IsKeyword(AlsoWord)
            || (listed == ListedIn.Body && _viewName is not null && StartsRules())
        );

    private QueryBlockModel? ParseList(ListedIn place)
    {
        var start = LocationOf(Current);

        if (ParseListed(place) is not { } queries)
        {
            return null;
        }

        var isBody = place == ListedIn.Body;

        if (!EndsAtRulesOfView(!isBody) && RefuseRulesOfView(!isBody))
        {
            return null;
        }

        return new QueryBlockModel(
            RowOfList,
            string.Empty,
            new EquatableArray<NameSegment>([]),
            new EquatableArray<QueryClause>([]),
            new SelectModel(new EquatableArray<SelectedMember>([])),
            start
        )
        {
            SourceQueries = new EquatableArray<SubqueryExpression>([.. queries]),
            IsList = true,
        };
    }

    private List<SubqueryExpression>? ParseListInParentheses()
    {
        _pos++; // '('

        return
            ParseListed(ListedIn.Parentheses) is { } queries
            && Expect(TokenKind.RightParen, "')' to close the queries")
            ? queries
            : null;
    }

    // list := query ('also' query)* ; query := let* 'from' … 'select' … | the name of one, which is read in parentheses alone
    private List<SubqueryExpression>? ParseListed(ListedIn place)
    {
        var queries = new List<SubqueryExpression>();

        while (true)
        {
            ExpectAtCursor("from", "let");

            if (place == ListedIn.Parentheses)
            {
                ExpectNamedQuery();
            }

            if (ParseListedQuery(place) is not { } query)
            {
                return null;
            }

            queries.Add(query);
            ExpectAtCursor(AlsoWord);

            if (!IsKeyword(AlsoWord))
            {
                return queries;
            }

            if (!TakeAlso(queries))
            {
                return null;
            }
        }
    }

    private bool TakeAlso(List<SubqueryExpression> queries)
    {
        if (queries.Count == QueryLimits.MaxSourceQueries)
        {
            Error($"at most {QueryLimits.MaxSourceQueries} queries are joined with 'also'");

            return false;
        }

        _pos++;

        return true;
    }

    private void ExpectNamedQuery() =>
        CursorHere?.Takes(
            new ExpectedSource(_cursor!.CurrentScope, IsNested: false) { IsOfQueries = true }
        );

    private SubqueryExpression? ParseListedQuery(ListedIn place)
    {
        if (StartsWrittenQuery(_pos))
        {
            return CountSourceQueries(1) ? ParseWrittenQuery(place) : null;
        }

        if (place == ListedIn.Parentheses && NamedQuery() is not null)
        {
            return ParseSourceQuery();
        }

        Error(
            Current.Kind == TokenKind.LeftParen
                ? "a query that 'also' joins has no parentheses of its own; write 'also from …'"
            : place == ListedIn.Body && Current.Kind == TokenKind.Identifier
                ? $"expected 'from' after 'also' but found '{Describe(Current)}'; the name of a query is read in parentheses, as in 'from e in (payments also refunds)'"
            : $"expected 'from', or the name that a 'let' gave to a query, but found '{Describe(Current)}'"
        );

        return null;
    }

    private SubqueryExpression? ParseWrittenQuery(ListedIn place)
    {
        var first = Current;
        _nextSelectsNull = true;
        _isSourceQuery = true;
        _listed = place;
        var (query, position) = ParseSubquery(_pos, _nesting, SubqueryRole.Listed);
        _nextSelectsNull = false;
        _isSourceQuery = false;
        _listed = ListedIn.None;
        _pos = position;

        return query is null
            ? null
            : new SubqueryExpression(
                query,
                TokenLocation.Between(_filePath, first, _tokens[_pos - 1])
            );
    }

    // '(…) also (…)' and 'a also b' after 'in', as 098 had them. A migration that a database ran has them for good.
    private List<SubqueryExpression>? ParseFormerList(SubqueryExpression first, int start)
    {
        var queries = new List<SubqueryExpression> { first };
        NoteFormerParentheses(start);

        while (IsKeyword(AlsoWord))
        {
            if (!TakeAlso(queries))
            {
                return null;
            }

            ExpectNamedQuery();
            var next = _pos;

            if (ParseSourceQuery() is not { } query)
            {
                return null;
            }

            NoteFormerParentheses(next);
            queries.Add(query);
        }

        _formerLists.Add((start, _pos - 1));

        if (!_isOfAMigration)
        {
            RefuseFormerList(start);
        }

        return queries;
    }

    // Of the query that starts at 'start' and was just read.
    private void NoteFormerParentheses(int start)
    {
        if (_tokens[start].Kind == TokenKind.LeftParen)
        {
            _formerParentheses.Add(start);
            _formerParentheses.Add(_pos - 1);
        }
    }

    private void RefuseFormerList(int start)
    {
        var written = RemovedAggregateSuggestion.JoinTokens(_tokens, start, _pos);

        _diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.RemovedDeclarationSyntax,
                TokenLocation.Between(_filePath, _tokens[start], _tokens[_pos - 1]),
                new EquatableArray<string>([$"'{written}'", $"'{NewTextOf(start, _pos)}'"])
            )
        );

        _hasRemovedForms = true;
    }

    // The tokens with the parentheses of each former list moved around it.
    private string NewTextOf(int start, int end)
    {
        var text = new List<Token>();

        for (var i = start; i < end; i++)
        {
            foreach (var _ in _formerLists.FindAll(x => x.First == i && x.Last < end))
            {
                text.Add(new Token(TokenKind.LeftParen, "(", 0, 1, 0, 0));
            }

            if (!_formerParentheses.Contains(i))
            {
                text.Add(_tokens[i]);
            }

            foreach (var _ in _formerLists.FindAll(x => x.Last == i && x.First >= start))
            {
                text.Add(new Token(TokenKind.RightParen, ")", 0, 1, 0, 0));
            }
        }

        return RemovedAggregateSuggestion.JoinTokens(text, 0, text.Count);
    }
}
