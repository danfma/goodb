using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The constraints a table is created with, out of those its entity declares, so that each of them is one the database
/// keeps, under a name of its own.
/// </summary>
internal static class TableConstraints
{
    /// <summary>
    /// A unique constraint over the columns of the key adds nothing: PostgreSQL keeps one constraint for both. Its name,
    /// when one was written with <c>as</c>, is the name of a key that a column declares, as PostgreSQL has it.
    /// </summary>
    public static CreateTableStatement Declare(CreateTableStatement table)
    {
        var columns = table.Columns.ToList();
        var constraints = (table.TableConstraints ?? []).ToList();
        var columnKey = columns.FirstOrDefault(x => x.PrimaryKey);

        var keyName = columnKey is null
            ? null
            : constraints.FirstOrDefault(x => x.IsNameWritten && IsUniqueOver(x, [columnKey.Name]));

        if (keyName is not null)
        {
            columns[columns.IndexOf(columnKey!)] = columnKey! with { PrimaryKey = false };

            constraints.Insert(0, keyName with { Kind = ConstraintIrKind.PrimaryKey });
        }

        var key =
            constraints.FirstOrDefault(x => x.Kind == ConstraintIrKind.PrimaryKey)?.Columns
            ?? (columnKey is null ? null : [columnKey.Name]);

        var kept = key is null
            ? constraints
            : constraints.Where(x => !IsUniqueOver(x, key)).ToList();

        return table with
        {
            Columns = columns,
            TableConstraints = kept.Count > 0 ? Named(kept) : null,
        };
    }

    // Two constraints of the generator can come to one name, as two checks of an entity, or to a written one: one that
    // says the same as another is left out, and one that says something else takes a number.
    private static List<ConstraintDef> Named(List<ConstraintDef> constraints)
    {
        var written = new HashSet<string>(
            constraints.Where(x => x.IsNameWritten).Select(x => ConstraintNames.AsStored(x.Name)),
            SqliteNameComparer.Instance
        );

        var generated = new Dictionary<string, ConstraintDef>(SqliteNameComparer.Instance);
        var result = new List<ConstraintDef>(constraints.Count);

        foreach (var constraint in constraints)
        {
            if (constraint.IsNameWritten)
            {
                result.Add(constraint);

                continue;
            }

            var name = NamesFor(constraint)
                .First(x =>
                    !written.Contains(x)
                    && (!generated.TryGetValue(x, out var taken) || SayTheSame(taken, constraint))
                );

            if (!generated.ContainsKey(name))
            {
                var named = constraint with { Name = name };
                generated.Add(name, named);
                result.Add(named);
            }
        }

        return result;
    }

    // The name the generator gave, and then the same with a number.
    private static IEnumerable<string> NamesFor(ConstraintDef constraint)
    {
        yield return constraint.Name;

        for (var number = 1; ; number++)
        {
            yield return ConstraintNames.Of(
                constraint.Name,
                number.ToString(CultureInfo.InvariantCulture)
            );
        }
    }

    private static bool IsUniqueOver(ConstraintDef constraint, IReadOnlyList<string> columns) =>
        constraint.Kind == ConstraintIrKind.Unique && constraint.Columns.SequenceEqual(columns);

    private static bool SayTheSame(ConstraintDef first, ConstraintDef second) =>
        first.Kind == second.Kind
        && first.CheckSql == second.CheckSql
        && first.Columns.SequenceEqual(second.Columns);
}
