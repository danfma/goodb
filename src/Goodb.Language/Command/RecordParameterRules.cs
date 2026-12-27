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
            .Bindings.Where(x => x.Command.Rows is not null)
            .Select(x =>
                Problem(
                    DiagnosticDescriptors.UnsupportedListInsert,
                    x.Command.Rows!.VariableLocation,
                    $"'{x.Name}' would hold many rows; an insert from a list is the last statement, or bound to no name"
                )
            );

        var statements = command.Bindings.Select(x => x.Command).Concat([command]);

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
