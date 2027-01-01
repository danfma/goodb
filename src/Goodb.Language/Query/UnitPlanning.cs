using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// Plans a unit once, and again where a computed member (106) decides how a <c>let</c> is written: whether a name is one, or a
/// column with the same name, is known only when what stands before it has a type, and that may be another <c>let</c>.
/// </summary>
internal static class UnitPlanning
{
    /// <param name="diagnostics">Where what the last plan reports goes.</param>
    /// <param name="plan">Plans the unit from the start, with what is known of the members that it reads.</param>
    public static T Plan<T>(
        List<DiagnosticInfo> diagnostics,
        System.Func<CalledFunctions, List<DiagnosticInfo>, T> plan
    )
    {
        var known = new List<ReadMember>();

        // Each plan after the first knows a member more, and the unit has only so many names.
        while (true)
        {
            var called = new CalledFunctions { Known = known };
            var found = new List<DiagnosticInfo>();
            var planned = plan(called, found);

            if (!called.WasAskedTooSoon)
            {
                diagnostics.AddRange(found);

                return planned;
            }

            known = [.. known, .. called.Members];
        }
    }
}
