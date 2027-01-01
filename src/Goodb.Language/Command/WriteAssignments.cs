using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Query;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// What a command writes into the columns of its row. The <c>set</c> of an update reads other rows through an aggregate
/// over a query (112), which is one value of the row that is updated.
/// </summary>
internal static class WriteAssignments
{
    /// <summary>
    /// The columns with their values; null where a value that holds a query cannot be translated, so that no command is
    /// written without it. The reason is reported through <paramref name="scope"/>, or with the schema.
    /// </summary>
    /// <param name="command">The command.</param>
    /// <param name="terminal">The last command of the mutation, which has its parameters.</param>
    /// <param name="assignments">Those of its assignments that write a column.</param>
    /// <param name="scope">The names of the command.</param>
    /// <param name="translator">What translates each of them.</param>
    /// <param name="nonNegative">Takes the caller's values that must not be negative.</param>
    /// <param name="diagnostics">Where what is wrong is reported.</param>
    public static List<SqlAssignment>? Translate(
        CommandModel command,
        CommandModel terminal,
        IReadOnlyList<Assignment> assignments,
        UnitScope scope,
        AssignmentTranslator translator,
        List<QueryParameter> nonNegative,
        List<DiagnosticInfo> diagnostics
    )
    {
        // The parser reads a query in the 'set' of an update alone.
        if (!assignments.Any(x => WriteQueries.AreIn(x.Value.Tree)))
        {
            return [.. assignments.SelectMany(translator.Translate)];
        }

        var written = new List<SqlAssignment>();
        var isWhole = true;

        var queries = new WriteQueries(
            scope,
            command,
            terminal,
            AggregateFunctions.OfAnAssignment,
            diagnostics
        );

        foreach (var assignment in assignments)
        {
            var holdsQuery = WriteQueries.AreIn(assignment.Value.Tree);
            scope.WriteQueries = holdsQuery ? queries : null;

            // Inside a query, a bare column name could mean either row.
            scope.QualifiesRoot = holdsQuery;

            var columns = translator.Translate(assignment);
            isWhole &= !holdsQuery || columns.Count > 0;
            written.AddRange(columns);
        }

        scope.WriteQueries = null;
        scope.QualifiesRoot = false;
        queries.AddNonNegativeTo(nonNegative);

        return isWhole && !queries.IsUnreadable ? written : null;
    }
}
