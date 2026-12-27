using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.Translation.PostgreSql;

/// <summary>
/// The indexes of one table as it was and as it is to be (063). PostgreSQL has them follow their table and its columns;
/// one whose table changes its schema is made again, as is one that reads a column of another type.
/// </summary>
/// <param name="taken">The names that relations of each schema have before the changes.</param>
/// <param name="tables">The tables of each schema after the changes, which take their names before an index changes its own.</param>
/// <param name="changes">Where the changes are told.</param>
internal sealed class IndexComparison(
    IReadOnlySet<(string? Schema, string Name)> taken,
    IReadOnlySet<(string? Schema, string Name)> tables,
    OrderedChanges changes
)
{
    /// <summary>The names of tables, keys, constraints and indexes in each schema, which no rename may take.</summary>
    public static IReadOnlySet<(string? Schema, string Name)> NamesOf(
        IReadOnlyList<PhysicalTable> before,
        IReadOnlyList<PhysicalTable> after
    )
    {
        var names = before
            .SelectMany(x =>
                IndexNamesOf(x).Append(x.Table.Name).Select(name => (x.Table.Schema, name))
            )
            .ToHashSet();

        names.UnionWith(after.Select(x => (x.Table.Schema, x.Table.Name)));

        return names;
    }

    /// <summary>The names that the indexes of a table hold in its schema, those of its constraints among them.</summary>
    public static IEnumerable<string> IndexNamesOf(PhysicalTable table) =>
        table
            .Constraints.Where(x => x.IsIndex())
            .Select(x => x.Name)
            .Concat(IndexesOf(table).Select(x => x.Name));

    public void Create(PhysicalTable table)
    {
        foreach (var index in IndexesOf(table))
        {
            changes.Add(ChangePhase.AddedConstraints, new CreateIndex(table.Table, index));
        }
    }

    public void Write(
        PhysicalTable before,
        PhysicalTable after,
        ColumnComparison columns,
        MemberOrigins origins
    )
    {
        var pairing = IndexPairs.Of(
            IndexesOf(before),
            IndexesOf(after),
            columns.Renames,
            PostgreSqlRenderer.Instance.IndexCondition
        );

        var retyped = columns.Retyped.ToList();
        var again = SqlWrittenAgain.Of(after, origins);

        var staying = pairing
            .Pairs.Where(x => !again.Holds(x.Before) && Stays(before, after, x, retyped))
            .ToList();

        var made = pairing.Pairs.Except(staying).ToList();

        foreach (var index in pairing.Removed.Concat(made.Select(x => x.Before)))
        {
            changes.Add(ChangePhase.DroppedConstraints, new DropIndex(before.Table, index));
        }

        foreach (var index in pairing.Added.Concat(made.Select(x => x.After)))
        {
            changes.Add(ChangePhase.AddedConstraints, new CreateIndex(after.Table, index));
        }

        foreach (var (was, will) in staying.Where(x => x.Before.Name != x.After.Name))
        {
            changes.Add(
                ChangePhase.RenamedConstraints,
                new RenameIndex(after.Table, was, will.Name)
            );
        }
    }

    private bool Stays(
        PhysicalTable before,
        PhysicalTable after,
        IndexPair pair,
        IReadOnlyList<string> retyped
    )
    {
        var schema = after.Table.Schema;
        var (was, will) = pair;

        if (before.Table.Schema != schema || Reads(will, retyped))
        {
            return false;
        }

        // A table may take the name that the index had, and another relation may hold the one it is to have.
        return was.Name == will.Name
            || (!taken.Contains((schema, will.Name)) && !tables.Contains((schema, was.Name)));
    }

    private static bool Reads(IndexDef index, IReadOnlyList<string> columns) =>
        index.Condition switch
        {
            null => false,
            // SQL is not read (061): one that may name the column is written again.
            SqlCondition sql => columns.Any(sql.Sql.MayName),
            { } condition => columns.Any(x =>
                PostgreSqlRenderer
                    .Instance.IndexCondition(condition)
                    .Contains($"\"{x}\"", StringComparison.Ordinal)
            ),
        };

    private static IReadOnlyList<IndexDef> IndexesOf(PhysicalTable table) =>
        table.Declared.Indexes ?? [];
}
