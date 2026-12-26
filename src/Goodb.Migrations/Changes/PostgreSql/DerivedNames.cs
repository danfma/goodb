using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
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

    private static readonly Regex QuotedName = new(
        "\"([^\"]*)\"",
        RegexOptions.None,
        TimeSpan.FromSeconds(1)
    );

    private static readonly Dictionary<string, string> NoRenames = [];

    /// <summary>
    /// The renames, in an order in which each name is free when it is taken. They run after the tables and columns
    /// were renamed.
    /// </summary>
    public static IReadOnlyList<DatabaseChange> Between(IReadOnlyList<RenamedTable> tables) =>
        InOrder(tables.SelectMany(RenamesOf).ToList());

    private static IEnumerable<PendingRename> RenamesOf(RenamedTable table) =>
        ConstraintRenames(table).Concat(ForeignKeyRenames(table));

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

    /// <summary>
    /// Pairs the constraints of a table with those it is to have, by what they say. The columns of those of
    /// <paramref name="before"/> are read under the names that <paramref name="renamed"/> gives them.
    /// </summary>
    public static ConstraintPairing Pair(
        IReadOnlyList<ConstraintDef> before,
        IReadOnlyList<ConstraintDef> after,
        IReadOnlyDictionary<string, string> renamed
    )
    {
        var left = after.ToList();
        var pairs = new List<ConstraintPair>();

        var waiting = before
            .Select(x =>
            {
                var now = x with { Columns = [.. x.Columns.Select(c => Renamed(renamed, c))] };

                return (Was: x, Now: now, Says: Says(now, renamed));
            })
            .ToList();

        // Those that keep their name are paired first: two of them may say the same.
        var unpaired = waiting.Where(x => !Take(x, y => y.Name == x.Now.Name)).ToList();

        var removed = unpaired.Where(x => !Take(x, _ => true)).Select(x => x.Was).ToList();

        return new ConstraintPairing(pairs, removed, left);

        bool Take(
            (ConstraintDef Was, ConstraintDef Now, string Says) constraint,
            Func<ConstraintDef, bool> alsoHolds
        )
        {
            if (!TakeSame(left, constraint.Says, alsoHolds, out var found))
            {
                return false;
            }

            pairs.Add(new ConstraintPair(constraint.Now, found));

            return true;
        }
    }

    private static IEnumerable<PendingRename> ForeignKeyRenames(RenamedTable table)
    {
        foreach (var key in table.Before.ForeignKeys ?? [])
        {
            var columns = key.Columns.Select(x => Renamed(table.Columns, x.Column)).ToList();

            var after = table.After.ForeignKeys?.FirstOrDefault(x =>
                x.Columns.Select(y => y.Column).SequenceEqual(columns)
            );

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
    public static IEnumerable<ConstraintDef> Kept(CreateTableStatement table)
    {
        var constraints = FoldedConstraints.KeptByPostgreSql(table);
        var columnKey = table.Columns.FirstOrDefault(x => x.PrimaryKey);

        return columnKey is null
            ? constraints
            : constraints.Prepend(
                new ConstraintDef(
                    ConstraintIrKind.PrimaryKey,
                    [columnKey.Name],
                    null,
                    ConstraintNames.OfColumnKey(table.Table.Name)
                )
            );
    }

    private static string Renamed(IReadOnlyDictionary<string, string> renamed, string column) =>
        renamed.TryGetValue(column, out var name) ? name : column;

    private static bool TakeSame(
        List<ConstraintDef> left,
        string says,
        Func<ConstraintDef, bool> alsoHolds,
        [NotNullWhen(true)] out ConstraintDef? constraint
    )
    {
        var at = left.FindIndex(x => Says(x, NoRenames) == says && alsoHolds(x));
        constraint = at < 0 ? null : left[at];

        if (at >= 0)
        {
            left.RemoveAt(at);
        }

        return at >= 0;
    }

    // What a constraint holds a row to, in the names the columns have now.
    private static string Says(
        ConstraintDef constraint,
        IReadOnlyDictionary<string, string> renamed
    )
    {
        var condition = constraint.Condition is null
            ? string.Empty
            : PostgreSqlRenderer.Instance.CheckCondition(constraint);

        return $"{constraint.Kind}|{string.Join(",", constraint.Columns)}|{WithNames(condition, renamed)}";
    }

    // A text of PostgreSQL has its quote doubled inside, so every other piece between quotes is outside of one.
    private static string WithNames(string sql, IReadOnlyDictionary<string, string> renamed)
    {
        var pieces = sql.Split('\'');

        for (var i = 0; i < pieces.Length; i += 2)
        {
            pieces[i] = QuotedName.Replace(
                pieces[i],
                x =>
                    renamed.TryGetValue(x.Groups[1].Value, out var name)
                        ? "\"" + name + "\""
                        : x.Value
            );
        }

        return string.Join("'", pieces);
    }
}

/// <summary>A constraint that a table keeps, as it was and as it is to be.</summary>
internal sealed record ConstraintPair(ConstraintDef Before, ConstraintDef After);

/// <summary>What becomes of the constraints of a table.</summary>
/// <param name="Pairs">Those that stay; <c>Before</c> has the columns under their new names.</param>
/// <param name="Removed">Those that go, as they were.</param>
/// <param name="Added">Those that come.</param>
internal sealed record ConstraintPairing(
    IReadOnlyList<ConstraintPair> Pairs,
    IReadOnlyList<ConstraintDef> Removed,
    IReadOnlyList<ConstraintDef> Added
);

/// <summary>A rename that waits for its turn.</summary>
internal sealed record PendingRename(
    TableRef Table,
    string From,
    string To,
    bool IsIndex,
    Func<string, string, DatabaseChange> Change
);
