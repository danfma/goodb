using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;

namespace Goodb.SourceGeneration.Schema;

/// <summary>What a database keeps of the constraints that a table is created with.</summary>
internal static class FoldedConstraints
{
    /// <summary>
    /// The constraints of <paramref name="table"/> that PostgreSQL keeps: of several unique constraints over the same
    /// columns in the same order it keeps one, the first that <c>CREATE TABLE</c> writes.
    /// </summary>
    public static IReadOnlyList<ConstraintDef> KeptByPostgreSql(CreateTableStatement table)
    {
        var constraints = table.TableConstraints ?? [];

        return constraints.Where((x, i) => !constraints.Take(i).Any(y => Folds(y, x))).ToList();
    }

    private static bool Folds(ConstraintDef first, ConstraintDef second) =>
        first.Kind == ConstraintIrKind.Unique
        && second.Kind == ConstraintIrKind.Unique
        && first.Columns.SequenceEqual(second.Columns);
}
