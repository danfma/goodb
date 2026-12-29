using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Changes.PostgreSql;

/// <summary>A table before and after a rename, of itself or of its columns.</summary>
/// <param name="Before">The table as it was.</param>
/// <param name="After">The table as it is to be.</param>
/// <param name="Columns">The new name of each column that was renamed, by its old one.</param>
internal sealed record RenamedTable(
    CreateTableStatement Before,
    CreateTableStatement After,
    IReadOnlyDictionary<string, string> Columns
);

/// <summary>
/// PostgreSQL renames no constraint with a column or a table. A constraint that says the same before and after, under
/// another name, is renamed, so that a later removal finds it (031, "Rename" and "Constraint names").
/// </summary>
internal static class DerivedNames
{
    private const string Aside = "goodb_aside_";

    /// <summary>
    /// The renames, in an order in which each name is free when it is taken. They run after the tables and columns
    /// were renamed.
    /// </summary>
    public static IReadOnlyList<DatabaseChange> Between(IReadOnlyList<RenamedTable> tables) =>
        InOrder(tables.SelectMany(x => RenamesOf(x, tables)).ToList());

    private static IEnumerable<PendingRename> RenamesOf(
        RenamedTable table,
        IReadOnlyList<RenamedTable> tables
    ) => ConstraintRenames(table).Concat(ForeignKeyRenames(table, tables));

    private static IEnumerable<PendingRename> ConstraintRenames(RenamedTable table) =>
        Pair(Kept(table.Before).ToList(), Kept(table.After).ToList(), table.Columns)
            .Pairs.Where(x => x.Before.Name != x.After.Name)
            .Select(x => RenameOf(table.After.Table, x));

    /// <summary>The rename that makes a constraint of <paramref name="table"/> have the name it is to have.</summary>
    public static PendingRename RenameOf(TableRef table, ConstraintPair pair) =>
        new(
            table,
            pair.Before.Name,
            pair.After.Name,
            IsIndex: pair.Before.Kind is ConstraintIrKind.PrimaryKey or ConstraintIrKind.Unique,
            (from, to) => new RenameConstraint(table, pair.Before with { Name = from }, to)
        );

    /// <summary>The constraints paired by what they say in the SQL of PostgreSQL.</summary>
    public static ConstraintPairing Pair(
        IReadOnlyList<ConstraintDef> before,
        IReadOnlyList<ConstraintDef> after,
        IReadOnlyDictionary<string, string> renamed
    ) => ConstraintPairs.Of(before, after, renamed, PostgreSqlRenderer.Instance.CheckCondition);

    private static IEnumerable<PendingRename> ForeignKeyRenames(
        RenamedTable table,
        IReadOnlyList<RenamedTable> tables
    )
    {
        foreach (var key in table.Before.ForeignKeys ?? [])
        {
            var now = AsItIsNow(key, table, tables);

            var after = (table.After.ForeignKeys ?? []).FirstOrDefault(x => IsTheSame(x, now));

            if (after is not null && after.Name != key.Name)
            {
                yield return new PendingRename(
                    table.After.Table,
                    key.Name,
                    after.Name,
                    IsIndex: false,
                    (from, to) =>
                        new RenameForeignKey(table.After.Table, after with { Name = from }, to)
                );
            }
        }
    }

    // The key under the names that its columns, and the table that it refers to, have by now.
    private static ForeignKeyDef AsItIsNow(
        ForeignKeyDef key,
        RenamedTable table,
        IReadOnlyList<RenamedTable> tables
    )
    {
        var referred = tables.FirstOrDefault(x => x.Before.Table == key.References);

        return key with
        {
            References = referred?.After.Table ?? key.References,
            Columns = new([
                .. key.Columns.Select(x => new ForeignKeyColumn(
                    ConstraintPairs.Renamed(table.Columns, x.Column),
                    referred is null
                        ? x.Referenced
                        : ConstraintPairs.Renamed(referred.Columns, x.Referenced)
                )),
            ]),
            SetNullColumns = new([
                .. key.SetNullColumns.Select(x => ConstraintPairs.Renamed(table.Columns, x)),
            ]),
        };
    }

    // Two declared keys may be over the same columns: then what each refers to says which is which.
    private static bool IsTheSame(ForeignKeyDef wanted, ForeignKeyDef now) =>
        wanted.IsDeclared == now.IsDeclared
        && wanted.DeleteRule == now.DeleteRule
        && wanted.SetNullColumns.SequenceEqual(now.SetNullColumns)
        && wanted.Columns.Select(x => x.Column).SequenceEqual(now.Columns.Select(x => x.Column))
        && (
            !now.IsDeclared
            || (wanted.References == now.References && wanted.Columns.SequenceEqual(now.Columns))
        );

    /// <summary>
    /// The changes that make the renames: one waits while another still holds the name it takes, and names that are
    /// exchanged go through one aside.
    /// </summary>
    public static IReadOnlyList<DatabaseChange> InOrder(IReadOnlyList<PendingRename> renames)
    {
        var pending = renames.ToList();
        var changes = new List<DatabaseChange>();
        var asides = 0;

        while (pending.Count > 0)
        {
            var free = pending.FindIndex(x => !pending.Any(y => Holds(y, x.To, x)));

            if (free >= 0)
            {
                changes.Add(pending[free].Change(pending[free].From, pending[free].To));
                pending.RemoveAt(free);
                continue;
            }

            var held = InExchange(pending);
            var exchanged = pending[held];
            var aside = Aside + (++asides);
            changes.Add(exchanged.Change(exchanged.From, aside));
            pending[held] = exchanged with { From = aside };
        }

        return changes;
    }

    // With no name free, the holders that one rename waits for end in names that are exchanged. Only one of those,
    // put aside, frees the others.
    private static int InExchange(List<PendingRename> pending)
    {
        var passed = new HashSet<int>();
        var at = 0;

        while (passed.Add(at))
        {
            var wanting = pending[at];
            at = pending.FindIndex(x => Holds(x, wanting.To, wanting));
        }

        return at;
    }

    // A name is one of its table; that of a key or a 'unique' is also the name of an index, which is one of its schema.
    private static bool Holds(PendingRename holder, string name, PendingRename wanting) =>
        holder.From == name
        && holder.Table.Schema == wanting.Table.Schema
        && (holder.Table == wanting.Table || (holder.IsIndex && wanting.IsIndex));

    /// <summary>
    /// Of the constraints of a table those that PostgreSQL has, the key that a column declares among them.
    /// </summary>
    public static IEnumerable<ConstraintDef> Kept(CreateTableStatement table) =>
        FoldedConstraints.KeptByPostgreSql(FoldedConstraints.DeclaredBy(table));
}

/// <summary>A rename that waits for its turn.</summary>
internal sealed record PendingRename(
    TableRef Table,
    string From,
    string To,
    bool IsIndex,
    Func<string, string, DatabaseChange> Change
);
