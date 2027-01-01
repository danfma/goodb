using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Expectations;

namespace Goodb.SourceGeneration.Parsing;

/// <content>
/// <c>any(from …)</c> and <c>all(from …)</c> in the <c>where</c> of an update and of a delete (104), and every aggregate
/// over a query in the <c>set</c> of an update (112).
/// </content>
internal sealed partial class UnitParser
{
    // The clauses of an update or of a delete, joined by '&&' (FR-026).
    private bool ParseFiltersOfWrite(CommandKind kind, ScopedName row, List<WhereClause> filters)
    {
        // The data statements of a migration take no query (031).
        _write = _isOfAMigration
            ? null
            : new WriteWithQueries(kind, row, AggregateFunctions.OfAFilter);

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
            _write = null;
        }
    }

    private bool ParseAssignmentsOfUpdate(ScopedName row, List<Assignment> assignments)
    {
        // The data statements of a migration take no query (031).
        _write = _isOfAMigration
            ? null
            : new WriteWithQueries(CommandKind.Update, row, AggregateFunctions.OfAnAssignment)
            {
                IsOfAssignments = true,
            };

        try
        {
            return ParseAssignmentBlock(row.Text, assignments, RowMemberUse.Update);
        }
        finally
        {
            _write = null;
        }
    }

    // Reads the query as one of a 'query' is read, among the names of the row that is written.
    private (QueryBlockModel? Query, int Position) ParseQueryOfWrite(
        int position,
        int nesting,
        SubqueryRole role
    )
    {
        var mark = _names.Mark;
        var (commandRow, inQuery) = (_commandRow, _inQuery);
        _names.Introduce(_write!.Row);
        _commandRow = null;
        _inQuery = true;
        _isInQueryOfWrite = true;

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
            _isInQueryOfWrite = false;
            _inQuery = inQuery;
            _commandRow = commandRow;
            _names.ForgetSince(mark);
        }
    }

    // Offers what leaves a filter out, which nothing inside a write takes.
    private void ExpectClauseLeftOut(string word)
    {
        if (!_isInQueryOfWrite)
        {
            ExpectAtCursor(word);
        }
    }

    // The 'when' was just read. What follows it is read on, so that nothing else is said of it.
    private void RefuseWhenInQueryOfWrite()
    {
        if (!_isInQueryOfWrite)
        {
            return;
        }

        Report(
            LocationOf(_tokens[_pos - 1]),
            DiagnosticDescriptors.AggregateNotAllowedHere,
            "when",
            $"a query in the {_write!.Written}",
            _write.RefusalOfWhen
        );
    }

    /// <summary>An update or a delete, one of whose clauses is being read.</summary>
    /// <param name="Kind">Which of them it is.</param>
    /// <param name="Row">The row that it writes.</param>
    /// <param name="Aggregates">What the clause takes over a query.</param>
    private sealed record WriteWithQueries(
        CommandKind Kind,
        ScopedName Row,
        IReadOnlyList<AggregateKind> Aggregates
    )
    {
        /// <summary>Whether the clause is the <c>set</c>, and not the <c>where</c>.</summary>
        public bool IsOfAssignments { get; init; }

        public string Written =>
            IsOfAssignments ? "'set' of an 'update'"
            : Kind == CommandKind.Update ? "'where' of an 'update'"
            : "'where' of a 'delete'";

        public string RefusalOfWhen =>
            IsOfAssignments
                ? AggregateRefusal.OfAFilterLeftOutOfAValue
                : AggregateRefusal.OfAFilterLeftOut;
    }
}
