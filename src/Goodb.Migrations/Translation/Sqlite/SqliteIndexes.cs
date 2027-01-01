using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.Translation.Sqlite;

/// <summary>
/// What becomes of the indexes of one table on SQLite (063). It renames none, so one whose name is to be another, as a
/// derived name is when its table is renamed, is made again.
/// </summary>
internal sealed record SqliteIndexes(
    IReadOnlyList<DatabaseChange> Dropped,
    IReadOnlyList<DatabaseChange> Created
)
{
    private static readonly SqliteRenderer Renderer = SqliteRenderer.Instance;

    public static SqliteIndexes Of(PhysicalTable before, PhysicalTable after, MemberOrigins origins)
    {
        var renamed = ColumnPair
            .Of(before, after, origins)
            .ToDictionary(x => x.Before.Definition.Name, x => x.After.Definition.Name);

        // A column that goes, or is made again, has in what is compared a name that no column has.
        foreach (var column in before.Columns)
        {
            renamed.TryAdd(column.Definition.Name, "\u0001" + column.Definition.Name);
        }

        var pairing = IndexPairs.Of(Held(before), Held(after), renamed, Renderer);

        var again = SqlWrittenAgain.Of(after, origins);

        var made = pairing
            .Pairs.Where(x =>
                again.Holds(x.Before)
                || Renderer.IndexName(before.Table, x.Before)
                    != Renderer.IndexName(after.Table, x.After)
            )
            .ToList();

        return new SqliteIndexes(
            [
                .. pairing
                    .Removed.Concat(made.Select(x => x.Before))
                    .Select(x => new DropIndex(before.Table, x)),
            ],
            [
                .. pairing
                    .Added.Concat(made.Select(x => x.After))
                    .Select(x => new CreateIndex(after.Table, x)),
            ]
        );
    }

    /// <summary>Those of a table that is new.</summary>
    public static IEnumerable<DatabaseChange> All(PhysicalTable table) =>
        Held(table).Select(x => new CreateIndex(table.Table, x));

    /// <summary>The names that those of a table have in the database.</summary>
    public static IEnumerable<string> NamesOf(PhysicalTable table) =>
        Held(table).Select(x => Renderer.IndexName(table.Table, x));

    /// <summary>Those of a table that SQLite holds.</summary>
    public static IReadOnlyList<IndexDef> Held(PhysicalTable table) =>
        [.. (table.Declared.Indexes ?? []).Where(x => !x.IsPostgreSqlOnly)];
}
