using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Applying;

/// <summary>A table that has row level security in the database.</summary>
/// <param name="QuotedName">Its name, as the database quotes it.</param>
/// <param name="Table">The table of the applied migrations.</param>
internal sealed record RowSecuredTable(string QuotedName, PhysicalTable Table);

/// <summary>
/// The tables and columns of the applied migrations that are not in a database (<c>ORM665</c>): one line for each table,
/// which names the migration that made what is missing, and one for each column that the database computes otherwise (116).
/// </summary>
/// <param name="Lacking">What is missing, or is a column that the database computes in another way.</param>
/// <param name="Reachable">
/// The tables that are there, without what is of a table or a column that is not: the rest of a review looks at these.
/// </param>
internal sealed record TableReview(
    IReadOnlyList<string> Lacking,
    IReadOnlyList<PhysicalTable> Reachable
)
{
    /// <summary>The columns that the database computes (116) whose expressions were not compared, with the reason.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>The tables that have row level security in the database, with a policy or without one (#465).</summary>
    public IReadOnlyList<RowSecuredTable> RowSecured { get; init; } = [];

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
        var warnings = new List<string>();
        var secured = new List<RowSecuredTable>();
        var translation = source.Sequence.Database.Translation;
        var gone = new HashSet<TableRef>();
        var goneColumns = new Dictionary<TableRef, HashSet<string>>();
        // The tables after each prefix of the history: a replay each, so each is made once.
        var history = new Dictionary<int, IReadOnlyList<PhysicalTable>>();

        IReadOnlyList<PhysicalTable> After(int count) =>
            history.TryGetValue(count, out var known)
                ? known
                : history[count] = source.TablesAfter([.. applied.Take(count)]);

        foreach (var table in tables)
        {
            var looked = await catalog
                .ColumnsThereAsync(table, cancellationToken)
                .ConfigureAwait(false);

            var (name, there) = looked;

            if (there is null)
            {
                gone.Add(table.Table);

                lacking.Add(
                    $"The table {name} is not there, which {MakerOf(source, applied, After, table, null)} made."
                );

                continue;
            }

            if (looked.HasRowSecurity)
            {
                secured.Add(new RowSecuredTable(name, table));
            }

            var computed = table
                .Columns.Select(x => x.Definition)
                .Where(x => x.Kept is not null && there.Contains(x.Name));

            foreach (var column in computed)
            {
                var found = await catalog
                    .ComputedColumnAsync(table.Table, column, cancellationToken)
                    .ConfigureAwait(false);

                if (found.Differences.Count > 0)
                {
                    lacking.Add(
                        $"{found.SaidOfDifferences} Make it again as: {translation.Written(column)}"
                    );
                }
                else if (found.Unread is { } reason)
                {
                    warnings.Add(found.SaidOfExpression(reason));
                }
            }

            var missing = table
                .Columns.Select(x => x.Definition.Name)
                .Where(x => !there.Contains(x))
                .ToList();

            if (missing.Count == 0)
            {
                continue;
            }

            goneColumns.Add(table.Table, missing.ToHashSet(StringComparer.Ordinal));

            // A kept column is not one of the entity: nothing is asked of it, and it is not named.
            var told = missing.Where(x => !kept.Contains((table.Declared.Entity!, x))).ToList();

            if (told.Count == 0)
            {
                continue;
            }

            var said = told.Select(x =>
                $"\"{x}\" (made by {MakerOf(source, applied, After, table, x)})"
            );

            lacking.Add($"The table {name} lacks the columns {string.Join(", ", said)}.");
        }

        return new TableReview(
            lacking,
            [
                .. tables
                    .Where(x => !gone.Contains(x.Table))
                    .Select(x => Without(x, goneColumns, translation)),
            ]
        )
        {
            Warnings = warnings,
            RowSecured = secured,
        };
    }

    // The first of them after which the table, or the column of it, is there.
    private static string MakerOf(
        IMigrationSource source,
        IReadOnlyList<MigrationName> applied,
        Func<int, IReadOnlyList<PhysicalTable>> after,
        PhysicalTable table,
        string? column
    )
    {
        var count = Enumerable
            .Range(1, applied.Count)
            .First(x =>
                after(x)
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

        // By what the constraint reads, not by its statement: that names the table and the constraint too.
        bool IsKept(ConstraintDef constraint) =>
            !constraint.Columns.Any(own.Contains)
            && !own.Any(x => translation.ConditionReads(constraint, x));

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
                        !x.Columns.SelectMany(y => y.ReadColumns).Any(own.Contains)
                        && !x.Include.Any(own.Contains)
                        && !own.Any(y => translation.ConditionReads(x, y))
                    ),
                ],
            },
        };
    }
}
