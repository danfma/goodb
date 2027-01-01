using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.Migrations.Translation;

/// <summary>
/// Makes of the changes of a statement that <c>adopt</c>s columns which the database computes (116) those that run: what
/// would make an adopted column only says it.
/// </summary>
/// <param name="Changes">The changes, with a <see cref="StatedColumn"/> in place of each adopted one.</param>
/// <param name="Adopted">What was adopted, which the whole migration is judged by.</param>
internal sealed record ColumnAdoption(
    IReadOnlyList<DatabaseChange> Changes,
    IReadOnlyList<AdoptedColumn> Adopted
)
{
    /// <param name="unit">The statements that were taken together.</param>
    /// <param name="changes">What they change.</param>
    /// <param name="after">The tables as they leave them.</param>
    /// <param name="database">What the database that the migration is for decides.</param>
    public static ColumnAdoption Of(
        ReplayUnit unit,
        IReadOnlyList<DatabaseChange> changes,
        IReadOnlyList<PhysicalTable> after,
        IDatabaseTranslation database
    )
    {
        var adopted = new List<AdoptedColumn>();
        var run = changes;

        foreach (var alter in unit.Alterations)
        {
            var name = $"{alter.Entity.Module}.{alter.Entity.Name}";
            var table = after.FirstOrDefault(x => x.Id == x.EntityId && x.Declared.Entity == name);

            foreach (var member in alter.Changes.OfType<AddMember>().Where(x => x.IsAdopted))
            {
                var column = table
                    ?.Columns.FirstOrDefault(x => x.Member == member.Member.Name)
                    ?.Definition;

                adopted.Add(new AdoptedColumn(unit, table?.Id, member.Member.Name, column));

                if (table is not null && column is not null)
                {
                    run =
                    [
                        .. database.Having(column, table.Table, run),
                        new StatedColumn(table.Table, column),
                    ];
                }
            }
        }

        return new ColumnAdoption(run, adopted);
    }
}

/// <summary>A column that a statement <c>adopt</c>s.</summary>
/// <param name="Unit">The statements it is of.</param>
/// <param name="Table">The entity whose table has it, or null when the same statements take the entity away.</param>
/// <param name="Member">The member that it is.</param>
/// <param name="Held">The column as the tables have it after the statements, or null when they have none of it.</param>
internal sealed record AdoptedColumn(ReplayUnit Unit, int? Table, string Member, ColumnDef? Held);
