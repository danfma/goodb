using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Translation;

/// <summary>
/// Makes of the changes of a statement that <c>adopt</c>s indexes (063) those that run: what would create an adopted
/// index, or give its name to one that goes, only says it.
/// </summary>
/// <param name="Changes">The changes, with a <see cref="StatedIndex"/> in place of each adopted one.</param>
/// <param name="Adopted">What was adopted, which the whole migration is judged by.</param>
internal sealed record IndexAdoption(
    IReadOnlyList<DatabaseChange> Changes,
    IReadOnlyList<AdoptedIndex> Adopted
)
{
    /// <param name="unit">The statements that were taken together.</param>
    /// <param name="changes">What they change.</param>
    /// <param name="after">The tables as they leave them.</param>
    /// <param name="database">What the database that the migration is for decides.</param>
    public static IndexAdoption Of(
        ReplayUnit unit,
        IReadOnlyList<DatabaseChange> changes,
        IReadOnlyList<PhysicalTable> after,
        IDatabaseTranslation database
    )
    {
        var adoption = new IndexAdoption(changes, []);

        var statements = unit
            .Steps.Select(x => x.Statement)
            .Distinct(ReferenceEqualityComparer.Instance)
            .OfType<AlterEntity>();

        foreach (var alter in statements)
        {
            var name = $"{alter.Entity.Module}.{alter.Entity.Name}";

            var table = after.FirstOrDefault(x => x.Id == x.EntityId && x.Declared.Entity == name);

            foreach (var added in alter.Changes.OfType<AddIndex>().Where(x => x.IsAdopted))
            {
                adoption = adoption.With(unit, added.Index, table, database);
            }
        }

        return adoption;
    }

    private IndexAdoption With(
        ReplayUnit unit,
        IndexModel adopted,
        PhysicalTable? table,
        IDatabaseTranslation database
    )
    {
        if (table is null)
        {
            var gone = new AdoptedIndex(
                unit,
                Table: null,
                adopted.SqlName ?? Listed(adopted),
                MembersOf(adopted),
                TableColumns: [],
                Held: null
            );

            return this with
            {
                Adopted = [.. Adopted, gone],
            };
        }

        var index = table.IndexName(adopted);
        var held = database.IndexesKept(table).FirstOrDefault(x => x.Name == index);

        // One of another database alone is none of this one's.
        if (held is null && (table.Declared.Indexes ?? []).Any(x => x.Name == index))
        {
            return this;
        }

        var said = new AdoptedIndex(
            unit,
            table.Id,
            index ?? Listed(adopted),
            MembersOf(adopted),
            [.. table.Columns.Select(x => x.Definition.Name)],
            held
        );

        // One that is not held is in no table by now, and the migration is judged for it.
        return held is null
            ? this with
            {
                Adopted = [.. Adopted, said],
            }
            : this with
            {
                Changes = [.. Saying(table.Table, held), new StatedIndex(table.Table, held)],
                Adopted = [.. Adopted, said],
            };
    }

    // The changes without those that make the adopted index: what makes it, and what renames to it one that says the same,
    // which goes instead, as the database has both.
    private IEnumerable<DatabaseChange> Saying(TableRef table, IndexDef held)
    {
        foreach (var change in Changes)
        {
            switch (change)
            {
                case CreateIndex created
                    when created.Index.Name == held.Name && created.Table == table:
                    break;
                case RenameIndex renamed when renamed.Name == held.Name && renamed.Table == table:
                    yield return new DropIndex(table, renamed.Index);
                    break;
                default:
                    yield return change;
                    break;
            }
        }
    }

    private static IReadOnlyList<string> MembersOf(IndexModel adopted) =>
        [
            .. adopted
                .Members.Concat(adopted.Include)
                .SelectMany(x => x.ReadNames)
                .Select(PartName.MemberOf)
                .Distinct(),
        ];

    private static string Listed(IndexModel adopted) =>
        string.Join(", ", adopted.Members.Select(x => x.Name));
}

/// <summary>An index that a statement <c>adopt</c>s.</summary>
/// <param name="Unit">The statements it is of.</param>
/// <param name="Table">The entity whose table has it, or null when the same statements take the entity away.</param>
/// <param name="Name">The name it has in the database.</param>
/// <param name="Members">The members of the entity that it names.</param>
/// <param name="TableColumns">The columns of the table where the <c>adopt</c> says it, some of which may not last.</param>
/// <param name="Held">The index as the tables have it after the statements, or null when they have none of it.</param>
internal sealed record AdoptedIndex(
    ReplayUnit Unit,
    int? Table,
    string Name,
    IReadOnlyList<string> Members,
    IReadOnlyList<string> TableColumns,
    IndexDef? Held
);
