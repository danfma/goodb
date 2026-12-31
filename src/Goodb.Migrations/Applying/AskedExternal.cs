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
/// The columns that are looked for, each as the last declaration says it and, where that is otherwise, as this one does: a
/// column differs when it is as neither says.
/// </param>
internal sealed record AskedExternal(
    PhysicalTable Table,
    IReadOnlyList<IReadOnlyList<ColumnDef>> Columns
)
{
    /// <summary>Whether a table and a view are both held, as the later declaration is of the other kind.</summary>
    public bool IsOfEitherKind { get; private init; }

    /// <summary>
    /// The same of the name that the last declaration gives, or null when that is this one. Where the database has that as it is
    /// asked for, it is past this declaration, and what is under this name is of no matter.
    /// </summary>
    public AskedExternal? UnderLastName { get; private init; }

    /// <summary>All that the declaration says: no other one follows it.</summary>
    public static AskedExternal Whole(PhysicalTable table) =>
        new(table, [.. table.Columns.Select(x => (IReadOnlyList<ColumnDef>)[x.Definition])]);

    /// <summary>Of a declaration, what the last one would refuse too.</summary>
    /// <param name="table">The declaration.</param>
    /// <param name="last">The last one.</param>
    /// <param name="isNamedAnew">Whether the last one gives the table another name.</param>
    public static AskedExternal HeldBy(PhysicalTable table, PhysicalTable last, bool isNamedAnew)
    {
        var declared = table.Columns.Select(x => x.Definition).ToLookup(x => x.Name);

        IReadOnlyList<IReadOnlyList<ColumnDef>> columns =
        [
            .. last
                .Columns.Select(x => x.Definition)
                .Where(x => declared.Contains(x.Name))
                .Select(x =>
                    (IReadOnlyList<ColumnDef>)[.. declared[x.Name].Prepend(x).DistinctBy(AskedOf)]
                ),
        ];

        var isOfEitherKind = table.External!.IsView != last.External!.IsView;

        return new AskedExternal(table, columns)
        {
            IsOfEitherKind = isOfEitherKind,
            UnderLastName = isNamedAnew
                ? new AskedExternal(last, columns) { IsOfEitherKind = isOfEitherKind }
                : null,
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
