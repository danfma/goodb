using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Applying;

/// <summary>
/// The tables and columns of the applied migrations that are not in a database (<c>ORM665</c>): one line for each table,
/// which names the migration that made what is missing.
/// </summary>
/// <param name="Lacking">What is missing.</param>
/// <param name="Reachable">
/// The tables that are there, without what is of a table or a column that is not: the rest of a review looks at these.
/// </param>
internal sealed record TableReview(
    IReadOnlyList<string> Lacking,
    IReadOnlyList<PhysicalTable> Reachable
)
{
    /// <param name="catalog">The tables of the database.</param>
    /// <param name="source">The migrations of the directory.</param>
    /// <param name="applied">Those that the database has, in the order it got them.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async ValueTask<TableReview> OfAsync(
        ITableLookup catalog,
        IMigrationSource source,
        IReadOnlyList<MigrationName> applied,
        CancellationToken cancellationToken
    )
    {
        var tables = source.TablesAfter(applied);
        var kept = source.KeptColumnsAfter(applied);
        var lacking = new List<string>();
        var gone = new HashSet<TableRef>();
        var goneColumns = new Dictionary<TableRef, HashSet<string>>();

        foreach (var table in tables)
        {
            var (name, there) = await catalog
                .ColumnsThereAsync(table, cancellationToken)
                .ConfigureAwait(false);

            if (there is null)
            {
                gone.Add(table.Table);

                lacking.Add(
                    $"The table {name} is not there, which {MakerOf(source, applied, table, null)} made."
                );

                continue;
            }

            var missing = table
                .Columns.Select(x => x.Definition.Name)
                .Where(x => !there.Contains(x) && !kept.Contains((table.Declared.Entity!, x)))
                .ToList();

            if (missing.Count == 0)
            {
                continue;
            }

            goneColumns.Add(table.Table, missing.ToHashSet(StringComparer.Ordinal));

            var said = missing.Select(x =>
                $"\"{x}\" (made by {MakerOf(source, applied, table, x)})"
            );

            lacking.Add($"The table {name} lacks the columns {string.Join(", ", said)}.");
        }

        var translation = source.Sequence.Database.Translation;

        return new TableReview(
            lacking,
            [
                .. tables
                    .Where(x => !gone.Contains(x.Table))
                    .Select(x => Without(x, goneColumns, translation)),
            ]
        );
    }

    // The first of them after which the table, or the column of it, is there.
    private static string MakerOf(
        IMigrationSource source,
        IReadOnlyList<MigrationName> applied,
        PhysicalTable table,
        string? column
    )
    {
        var count = Enumerable
            .Range(1, applied.Count)
            .First(x =>
                source
                    .TablesAfter([.. applied.Take(x)])
                    .Any(y =>
                        y.Id == table.Id
                        && y.EntityId == table.EntityId
                        && (column is null || y.Columns.Any(z => z.Definition.Name == column))
                    )
            );

        var name = applied[count - 1];

        return source.Sequence.Migrations.First(x => x.File.Name == name).File.Label;
    }

    private static PhysicalTable Without(
        PhysicalTable table,
        Dictionary<TableRef, HashSet<string>> goneColumns,
        IDatabaseTranslation translation
    )
    {
        var own = goneColumns.GetValueOrDefault(table.Table) ?? [];

        bool IsKept(ConstraintDef constraint) =>
            !constraint.Columns.Any(own.Contains)
            && !own.Any(x =>
                translation
                    .Written(table.Table, constraint)
                    .Contains($"\"{x}\"", StringComparison.Ordinal)
            );

        // A key to a table that is not there is of the table that has it, which lacks it, and is told.
        bool IsThere(PhysicalForeignKey key) =>
            !key.Definition.Columns.Any(x => own.Contains(x.Column));

        return table with
        {
            Columns = [.. table.Columns.Where(x => !own.Contains(x.Definition.Name))],
            Constraints = [.. table.Constraints.Where(IsKept)],
            ForeignKeys = [.. table.ForeignKeys.Where(IsThere)],
            Declared = table.Declared with
            {
                Columns = [.. table.Declared.Columns.Where(x => !own.Contains(x.Name))],
                TableConstraints = table.Declared.TableConstraints?.Where(IsKept).ToList(),
                Indexes =
                [
                    .. table.Declared.Indexes.Where(x =>
                        !x.Columns.Any(y => own.Contains(y.Column))
                        && !own.Any(y => translation.ConditionReads(x, y))
                    ),
                ],
            },
        };
    }
}
