using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>What a database keeps of the constraints that a table is created with.</summary>
internal static class FoldedConstraints
{
    /// <summary>
    /// The constraints of <paramref name="table"/> that PostgreSQL keeps: of several unique constraints over the same
    /// columns in the same order it keeps one, the first that <c>CREATE TABLE</c> writes.
    /// </summary>
    public static IReadOnlyList<ConstraintDef> KeptByPostgreSql(CreateTableStatement table) =>
        KeptByPostgreSql(table.TableConstraints ?? []);

    /// <summary>
    /// Of these constraints of one table, in the order they are written, those that PostgreSQL keeps. One of another
    /// database alone (061) is none of them.
    /// </summary>
    public static IReadOnlyList<ConstraintDef> KeptByPostgreSql(
        IEnumerable<ConstraintDef> constraints
    )
    {
        var given = constraints.Where(x => x.IsIn(DatabaseName.PostgreSql)).ToList();

        return given.Where((x, i) => !given.Take(i).Any(y => Folds(y, x))).ToList();
    }

    /// <summary>
    /// Every constraint that a <c>CREATE TABLE</c> declares, the key that a column declares among them.
    /// </summary>
    public static IEnumerable<ConstraintDef> DeclaredBy(CreateTableStatement table)
    {
        var constraints = table.TableConstraints ?? [];
        var columnKey = table.Columns.FirstOrDefault(x => x.PrimaryKey);

        return columnKey is null
            ? constraints
            : constraints.Prepend(
                new ConstraintDef(
                    ConstraintIrKind.PrimaryKey,
                    [columnKey.Name],
                    null,
                    ConstraintNames.OfColumnKey(table.Table.Name)
                )
            );
    }

    private static bool Folds(ConstraintDef first, ConstraintDef second) =>
        first.Kind == ConstraintIrKind.Unique
        && second.Kind == ConstraintIrKind.Unique
        && first.Columns.SequenceEqual(second.Columns);
}
