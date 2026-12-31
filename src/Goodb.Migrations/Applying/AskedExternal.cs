using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Applying;

/// <summary>
/// What a database is asked of one external entity (049) or view (099). A declaration that a later one follows may be of
/// what the database no longer has, so what both say, and what the later one says, is held (#331).
/// </summary>
/// <param name="Table">It, as the declaration says it, under the name that the database has for it then.</param>
/// <param name="Columns">
/// The columns that are looked for, each as every declaration of it that is held says it, and first as the message does: a
/// column differs when it is as none of them says.
/// </param>
internal sealed record AskedExternal(
    PhysicalTable Table,
    IReadOnlyList<IReadOnlyList<ColumnDef>> Columns
)
{
    /// <summary>Whether a table and a view are both held, as the later declaration is of the other kind.</summary>
    public bool IsOfEitherKind { get; private init; }

    /// <summary>
    /// The name that the later declaration gives, or null when it is the same. When it alone is there, the database is past
    /// this declaration, and nothing more is asked.
    /// </summary>
    public TableRef? LaterName { get; private init; }

    /// <summary>All that the declaration says: no other one follows it.</summary>
    public static AskedExternal Whole(PhysicalTable table) =>
        new(table, [.. table.Columns.Select(x => (IReadOnlyList<ColumnDef>)[x.Definition])]);

    /// <summary>Of a declaration, what the last one would refuse too.</summary>
    /// <param name="table">The declaration.</param>
    /// <param name="earlier">Those before it that are asked for at the same moment, the newest first.</param>
    /// <param name="last">The last one.</param>
    /// <param name="hasLaterName">Whether the last one gives the table another name.</param>
    public static AskedExternal HeldBy(
        PhysicalTable table,
        IEnumerable<PhysicalTable> earlier,
        PhysicalTable last,
        bool hasLaterName
    )
    {
        var declared = earlier
            .Prepend(table)
            .SelectMany(x => x.Columns)
            .Select(x => x.Definition)
            .ToLookup(x => x.Name);

        var columns = last
            .Columns.Select(x => x.Definition)
            .Where(x => declared.Contains(x.Name))
            .Select(x =>
                (IReadOnlyList<ColumnDef>)[.. declared[x.Name].Append(x).DistinctBy(AskedOf)]
            );

        return new AskedExternal(table, [.. columns])
        {
            IsOfEitherKind = table.External!.IsView != last.External!.IsView,
            LaterName = hasLaterName ? last.Table : null,
        };
    }

    /// <summary>Whether a database is asked the same of two declarations, their names aside.</summary>
    public static bool IsSame(PhysicalTable one, PhysicalTable other) =>
        one.External!.IsView == other.External!.IsView
        && one.Columns.Select(x => AskedOf(x.Definition))
            .SequenceEqual(other.Columns.Select(x => AskedOf(x.Definition)));

    // Whether a member may be missing, and its name, are not looked for.
    private static (string, GoodbType, DatabaseColumnType?, bool) AskedOf(ColumnDef column) =>
        (column.Name, column.DslType, column.ColumnType, column.IsGenerated || column.HasDefault);
}
