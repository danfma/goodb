using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Query;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// What is known of the own parts of the references that one block writes by parts (086). An optional reference is there
/// whole or not at all, which the <c>CHECK</c> of its table holds: a literal <c>null</c> beside a part that has a value is
/// told here (#116), and what only the call knows is left to the database.
/// </summary>
internal sealed class WrittenReferenceParts(string alias, UnitScope scope)
{
    private readonly List<Assignment> _missing = [];
    private readonly List<Assignment> _present = [];

    /// <summary>Takes a part that is assigned a literal <c>null</c>.</summary>
    public void AddMissing(Assignment part) => _missing.Add(part);

    /// <summary>Takes a part whose value is never null. One with a '??' in it is not judged.</summary>
    public void AddPresent(Assignment part)
    {
        if (part.Value.Tree?.DescendantsAndSelf().OfType<CoalesceExpression>().Any() != true)
        {
            _present.Add(part);
        }
    }

    /// <summary>Says once of each reference that it is half missing (<c>ORM636</c>), at the first <c>null</c>.</summary>
    public void ReportHalfMissing()
    {
        foreach (var missing in _missing.GroupBy(x => x.Column).Select(x => x.First()))
        {
            // What 'same' copied whole is told where it was written (083), and a 'null' that it copied is one 'null'.
            if (
                _present.FirstOrDefault(x => x.Column == missing.Column) is not { } present
                || (missing.IsCopied && present.IsCopied)
                || scope.IsReported(
                    DiagnosticDescriptors.InvalidReferencePartAssignment,
                    missing.Value.Location
                )
            )
            {
                continue;
            }

            var part = $"{alias}.{missing.WrittenTarget}";

            var advice = missing.IsCopied
                ? $"'same' copies that null, so give '{part}' a value too in the block of 'same'"
                : $"give every own part a value, or write '{alias}.{missing.Column} = null'";

            scope.Report(
                DiagnosticDescriptors.InvalidReferencePartAssignment,
                missing.Value.Location,
                $"'{missing.Column}' is there whole or not at all, and '{part}' is null beside the value of '{alias}.{present.WrittenTarget}'; {advice}"
            );
        }
    }
}
