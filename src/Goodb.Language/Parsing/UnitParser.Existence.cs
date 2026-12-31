using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <content><c>any(from …)</c> and <c>all(from …)</c> in the <c>where</c> of an update and of a delete (104).</content>
internal sealed partial class UnitParser
{
    // The clauses of an update or of a delete, joined by '&&' (FR-026).
    private bool ParseFiltersOfWrite(CommandKind kind, ScopedName row, List<WhereClause> filters)
    {
        // The data statements of a migration take no query (031).
        _filtered = _isOfAMigration ? null : new FilteredWrite(kind, row);

        try
        {
            do
            {
                if (!ParseWherePredicate(filters))
                {
                    return false;
                }
            } while (ConsumeKeyword("where"));

            return true;
        }
        finally
        {
            _filtered = null;
        }
    }

    // Reads the query as one of a 'query' is read, among the names of the row that is written.
    private (QueryBlockModel? Query, int Position) ParseExistence(
        int position,
        int nesting,
        SubqueryRole role
    )
    {
        var mark = _names.Mark;
        var (commandRow, inQuery) = (_commandRow, _inQuery);
        _names.Introduce(_filtered!.Row);
        _commandRow = null;
        _inQuery = true;
        _isInExistence = true;

        try
        {
            var read = ParseSubquery(position, nesting, role);

            if (
                read.Query is { } query
                && QueryLimits.Of(query, query.Location) is var (location, message)
            )
            {
                _diagnostics.Add(
                    new DiagnosticInfo(
                        DiagnosticDescriptors.SyntaxError,
                        location,
                        new EquatableArray<string>([message])
                    )
                );

                return (null, read.Position);
            }

            return read;
        }
        finally
        {
            _isInExistence = false;
            _inQuery = inQuery;
            _commandRow = commandRow;
            _names.ForgetSince(mark);
        }
    }

    // Offers what leaves a filter out, which nothing inside a write takes.
    private void ExpectClauseLeftOut(string word)
    {
        if (!_isInExistence)
        {
            ExpectAtCursor(word);
        }
    }

    // The 'when' was just read. What follows it is read on, so that nothing else is said of it.
    private void RefuseWhenInExistence()
    {
        if (!_isInExistence)
        {
            return;
        }

        Report(
            LocationOf(_tokens[_pos - 1]),
            DiagnosticDescriptors.AggregateNotAllowedHere,
            "when",
            $"a query in the 'where' of {_filtered!.Written}",
            AggregateRefusal.OfAFilterLeftOut
        );
    }

    /// <summary>An update or a delete whose <c>where</c> is being read.</summary>
    /// <param name="Kind">Which of them it is.</param>
    /// <param name="Row">The row that it writes.</param>
    private sealed record FilteredWrite(CommandKind Kind, ScopedName Row)
    {
        public string Written => Kind == CommandKind.Update ? "an 'update'" : "a 'delete'";
    }
}
