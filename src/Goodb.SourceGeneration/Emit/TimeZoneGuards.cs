using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;

namespace Goodb.SourceGeneration.Emit;

/// <summary>
/// Judges the names of time zones that the caller and the session give (093) before the first statement of a unit is
/// sent. It reads the values of the session of the locals that <see cref="SessionRequirements"/> declares, and the
/// members of records, so it comes after those and after the checks that the records are there.
/// </summary>
internal static class TimeZoneGuards
{
    public static void Write(SourceWriter writer, IEnumerable<IReadOnlyList<SqlBind>> statements)
    {
        var names = statements
            .SelectMany(x => x)
            .Where(x => x is { NamesTimeZone: true, Input: ParameterInput or SessionInput })
            .GroupBy(static x => BoundExpression.Of(x), static x => x.Guards);

        foreach (var name in names)
        {
            var require = $"global::Goodb.Abstractions.Mapping.TimeZoneName.Require({name.Key});";

            // The zone of an optional filter is in the SQL only where the filter is on.
            if (name.Any(x => x.Count == 0))
            {
                writer.Line(require);

                continue;
            }

            var conditions = name.Select(PreparedStatementWriter.Condition).Distinct();

            writer.Open($"if ({string.Join(" || ", conditions)})");
            writer.Line(require);
            writer.Close();
        }
    }
}
