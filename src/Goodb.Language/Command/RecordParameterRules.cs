using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Command;

/// <summary>What the parameters that hold records, and the inserts from them, cannot be (055).</summary>
internal static class RecordParameterRules
{
    /// <param name="command">The mutation, whose parameters are as they were parsed.</param>
    public static IReadOnlyList<DiagnosticInfo> Problems(CommandModel command)
    {
        var bindings = command
            .Preceding.Where(x => x is { Binding: not null, Command.Rows: not null })
            .Select(x =>
                Problem(
                    DiagnosticDescriptors.UnsupportedListInsert,
                    x.Command.Rows!.VariableLocation,
                    $"'{x.Binding}' would hold many rows; write an insert from a list without 'with'"
                )
            );

        var statements = command.Preceding.Select(x => x.Command).Append(command);

        return [.. bindings, .. statements.SelectMany(x => OfList(x, command))];
    }

    private static IEnumerable<DiagnosticInfo> OfList(CommandModel statement, CommandModel unit)
    {
        if (statement.Rows is not { } rows)
        {
            yield break;
        }

        var list = unit.Parameters.FirstOrDefault(x => x.Name == rows.Parameter);

        if (list is not { HoldsRecordList: true })
        {
            yield return Problem(
                DiagnosticDescriptors.NoListOfRecords,
                rows.ParameterLocation,
                $"'{rows.Parameter}' is no parameter of a list of records, such as 'List<NewItem>', which 'from … in' takes"
            );
        }
    }

    private static DiagnosticInfo Problem(
        DiagnosticDescriptor descriptor,
        LocationInfo location,
        string message
    ) => new(descriptor, location, new EquatableArray<string>([message]));
}
