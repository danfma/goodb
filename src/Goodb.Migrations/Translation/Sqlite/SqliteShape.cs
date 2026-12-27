using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Translation.Sqlite;

/// <summary>
/// A table as SQLite holds it, which is one <c>CREATE TABLE</c>: its columns, those that are kept among them, its
/// constraints and its foreign keys. Those of PostgreSQL alone (061) are not among its constraints.
/// </summary>
/// <param name="Table">The table as the migrations have it.</param>
/// <param name="Keys">The foreign keys that the database has of it.</param>
internal sealed record SqliteShape(PhysicalTable Table, IReadOnlyList<PhysicalForeignKey> Keys)
{
    /// <summary>With the keys that the table is to have, those whose target comes later among them.</summary>
    public static SqliteShape Of(PhysicalTable table) =>
        new(table, [.. table.ForeignKeys, .. table.AwaitedForeignKeys]);

    /// <summary>
    /// As the SQL of a person leaves it. A key whose target comes later is there only when the table had it already: the
    /// one of a reference that is new is made when its target is.
    /// </summary>
    /// <param name="table">The table afterwards.</param>
    /// <param name="was">As it was, or null when it is new.</param>
    /// <param name="origins">What each member was called before.</param>
    public static SqliteShape Made(PhysicalTable table, SqliteShape? was, MemberOrigins origins) =>
        new(
            table,
            [
                .. table.ForeignKeys,
                .. table.AwaitedForeignKeys.Where(x =>
                    was?.Keys.Any(y =>
                        y.Member == origins.Before(new(table.Id, x.Member))
                        && y.TargetId == x.TargetId
                    ) == true
                ),
            ]
        );

    public CreateTableStatement Statement
    {
        get
        {
            var declared = OfSqlite(FoldedConstraints.DeclaredBy(Table.Declared)).ToList();

            var keptUniques = OfSqlite(Table.Constraints)
                .Where(x => !declared.Any(y => y.Name == x.Name));

            return Table.Declared with
            {
                Columns = [.. Table.Columns.Select(x => x.Definition)],
                TableConstraints =
                [
                    .. OfSqlite(Table.Declared.TableConstraints ?? []),
                    .. keptUniques,
                ],
                ForeignKeys = [.. Keys.Select(x => x.Definition)],
            };
        }
    }

    private static IEnumerable<ConstraintDef> OfSqlite(IEnumerable<ConstraintDef> constraints) =>
        constraints.Where(x => x.IsIn(DatabaseName.Sqlite));
}
