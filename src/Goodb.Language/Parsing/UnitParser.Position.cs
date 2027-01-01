using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Expectations;

namespace Goodb.SourceGeneration.Parsing;

// 122: 'after <value>' beside each key of an 'order by', and the 'when' that ends it.
internal sealed partial class UnitParser
{
    private const string AfterWord = "after";

    // The current token is 'order'. Null after reporting what is wrong with the 'when'.
    private OrderClause? ParseOrderClause()
    {
        var first = _pos;
        _pos++;
        var terms = new List<OrderTerm>();
        ParseOrderBy(terms, ParseAfter);

        var clause = new OrderClause(new EquatableArray<OrderTerm>([.. terms]))
        {
            Text = TextBetween(first, _pos - 1),
        };

        if (!clause.HasPosition)
        {
            return clause;
        }

        return ParseWhenOfPosition(first) is { } guards
            ? clause with
            {
                When = new EquatableArray<ParameterExpression>([.. guards]),
            }
            : null;
    }

    private OrderTerm? RefuseAfter(OrderTerm term)
    {
        if (!IsKeyword(AfterWord))
        {
            return term;
        }

        ReportInvalidUpdateSelection(
            LocationOf(Current),
            "'after' says where a page of a query begins, and an 'update' has no pages; write the condition in its 'where'"
        );

        return null;
    }

    // The key with the value after it, if it has one. Null after reporting what is wrong with that.
    private OrderTerm? ParseAfter(OrderTerm term)
    {
        ExpectAtCursor(AfterWord);

        if (!IsKeyword(AfterWord))
        {
            return term;
        }

        _pos++;

        if (CursorHere is { } cursor)
        {
            cursor.Takes(
                new ExpectedValue(ScopeOfPosition(cursor.CurrentScope), OpensQuery: false)
                {
                    IsParameterOnly = true,
                }
            );
        }

        if (ParseExpression() is not { } value)
        {
            return null;
        }

        if (IsKeyword("ascending") || IsKeyword("descending"))
        {
            Error($"'{Current.Text}' stands before 'after', beside the key that it is of");

            return null;
        }

        return IsKeyword("when") && RefuseWhenBeforeAnotherKey()
            ? null
            : term with
            {
                After = value,
            };
    }

    // The parameters of the 'when', none without one. Null after reporting what is wrong with it.
    private List<ParameterExpression>? ParseWhenOfPosition(int first)
    {
        var guards = new List<ParameterExpression>();

        ExpectClauseLeftOut("when");

        if (ConsumeKeyword("when") && !ParseGuards(guards))
        {
            return null;
        }

        // Another key, or a 'when' that goes on, may be to follow.
        if (Current.Kind == TokenKind.EndOfFile)
        {
            _end = CutShortEnd.WhenMayFollow(_tokens[first].Start);
        }

        return guards;
    }

    // A 'when' is of the whole position. The current token is one that stands after a key; false where it is the last.
    private bool RefuseWhenBeforeAnotherKey()
    {
        var word = _pos;
        var end = word + 1;

        while (
            _tokens[end].Kind == TokenKind.Identifier && _tokens[end + 1].Kind == TokenKind.AmpAmp
        )
        {
            end += 2;
        }

        if (_tokens[end].Kind != TokenKind.Identifier || _tokens[end + 1].Kind != TokenKind.Comma)
        {
            return false;
        }

        Report(
            LocationOf(_tokens[word]),
            DiagnosticDescriptors.InvalidPosition,
            "the keys of an 'order by' are one position, and not a filter each; write one 'when' after the last key, with every parameter that may be missing"
        );

        _pos = end + 1;

        return true;
    }

    // What is one value for the whole query: a 'let' before the 'from' of this query or of one around it,
    // and a parameter.
    private static CursorScope ScopeOfPosition(CursorScope scope) =>
        new(
            [.. scope.Names.Where(x => x is { IsBeforeFrom: true, Query: null })],
            [.. scope.Parameters.Where(x => !x.IsList)],
            []
        );
}
