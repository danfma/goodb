using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The checks of a table, so that each one the database keeps has a name of its own.</summary>
internal static class TableChecks
{
    /// <summary>
    /// The constraints with a name for each check. Two can come to one name, as two checks of an entity, or to one given
    /// with <c>as</c>, which stays as it is. A check that says what an earlier one of its name says is left out, and one
    /// that says something else takes a number, so the name of each depends only on what is declared before it and on
    /// the written names.
    /// </summary>
    public static List<ConstraintDef> Named(IReadOnlyList<ConstraintDef> constraints)
    {
        var written = new HashSet<string>(
            constraints.Where(x => x.IsNameWritten).Select(x => ConstraintNames.AsStored(x.Name)),
            SqliteNameComparer.Instance
        );

        var generated = new Dictionary<string, ConstraintDef>(SqliteNameComparer.Instance);
        var result = new List<ConstraintDef>(constraints.Count);

        foreach (var constraint in constraints)
        {
            var isCheck = constraint.Kind is ConstraintIrKind.Check or ConstraintIrKind.Regex;

            if (!isCheck || constraint.IsNameWritten)
            {
                result.Add(constraint);

                continue;
            }

            var name = FreeName(constraint, written, generated);

            if (!generated.ContainsKey(name))
            {
                var named = constraint with { Name = name };
                generated.Add(name, named);
                result.Add(named);
            }
        }

        return result;
    }

    // The first of name, name_1, name_2… that is not written and that no check saying something else has.
    private static string FreeName(
        ConstraintDef constraint,
        HashSet<string> written,
        Dictionary<string, ConstraintDef> generated
    )
    {
        var name = constraint.Name;
        var number = 0;

        while (
            written.Contains(name)
            || (generated.TryGetValue(name, out var taken) && !SayTheSame(taken, constraint))
        )
        {
            number++;

            name = ConstraintNames.Of(
                constraint.Name,
                number.ToString(CultureInfo.InvariantCulture)
            );
        }

        return name;
    }

    private static bool SayTheSame(ConstraintDef first, ConstraintDef second) =>
        first.Kind == second.Kind
        && first.CheckSql == second.CheckSql
        && first.Columns.SequenceEqual(second.Columns);
}
