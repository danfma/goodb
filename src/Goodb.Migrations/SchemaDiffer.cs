using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Goodb.Abstractions.Migrations;

namespace Goodb.Migrations;

/// <summary>
/// Computes the dialect-neutral difference between two <see cref="SchemaSnapshot"/>s (Feature 014).
/// Prototype scope: additive operations (create schema/table, add column/constraint) are generated
/// normally; drops are generated but flagged destructive; column/constraint *alterations* that are not
/// safely derivable are reported as <see cref="UnsupportedChange"/> rather than guessed. Deterministic:
/// inputs are processed in a stable order so the same change always yields the same operations (SC-007).
/// </summary>
public static class SchemaDiffer
{
    private const int PostgreSqlNameBytes = 63;

    /// <summary>Diffs <paramref name="before"/> → <paramref name="after"/> into neutral operations.</summary>
    public static SchemaDiff Diff(SchemaSnapshot before, SchemaSnapshot after)
    {
        var ops = new List<MigrationOperation>();
        var unsupported = new List<UnsupportedChange>();

        // Foreign keys that go away are dropped first: PostgreSQL drops neither a column's constraint twice nor a
        // table that another one refers to (024).
        var keptForeignKeys = new HashSet<((string, string), string, ForeignKeyTarget, string)>(
            ForeignKeys(after).Select(Identity)
        );

        foreach (var x in ForeignKeys(before).Where(x => !keptForeignKeys.Contains(Identity(x))))
        {
            ops.Add(
                new DropConstraintOperation(x.Table.Schema, x.Table.Name, x.Constraint.Name)
                {
                    IsNameExplicit = x.Table.IsNameExplicit,
                }
            );
        }

        // New schemas (ordered).
        var beforeSchemas = new HashSet<string>(before.Schemas, StringComparer.Ordinal);
        foreach (
            var schema in after
                .Schemas.Where(s => !beforeSchemas.Contains(s))
                .OrderBy(s => s, StringComparer.Ordinal)
        )
        {
            ops.Add(new CreateSchemaOperation(schema));
        }

        var beforeTables = Index(before.Tables, Key);
        var afterTables = Index(after.Tables, Key);

        // Created tables (stable order).
        foreach (var t in after.Tables.Where(t => !beforeTables.ContainsKey(Key(t))))
        {
            ops.Add(new CreateTableOperation(t));
        }

        // Altered tables present in both: column + constraint diffs.
        foreach (var t in after.Tables.Where(t => beforeTables.ContainsKey(Key(t))))
        {
            DiffTable(beforeTables[Key(t)], t, ops, unsupported);
        }

        // Dropped tables (destructive), stable order.
        foreach (var t in before.Tables.Where(t => !afterTables.ContainsKey(Key(t))))
        {
            ops.Add(new DropTableOperation(t.Schema, t.Name) { IsNameExplicit = t.IsNameExplicit });
        }

        return new SchemaDiff(ops, unsupported);
    }

    private static void DiffTable(
        TableSnapshot before,
        TableSnapshot after,
        List<MigrationOperation> ops,
        List<UnsupportedChange> unsupported
    )
    {
        var beforeCons = Index(before.Constraints, c => c.Name);
        var afterCons = Index(after.Constraints, c => c.Name);
        var renamed = CutNameRenames(before, after);

        foreach (var (from, to) in renamed)
        {
            ops.Add(
                new RenameConstraintOperation(after.Schema, after.Name, from, to)
                {
                    IsNameExplicit = after.IsNameExplicit,
                }
            );
        }

        // Removed and changed constraints (destructive) go before the columns: PostgreSQL drops a constraint
        // together with its column, and then has none to drop. Foreign keys are dropped before anything else.
        foreach (
            var c in before.Constraints.Where(c =>
                c.References is null
                && !renamed.ContainsKey(c.Name)
                && (!afterCons.TryGetValue(c.Name, out var kept) || !ConstraintEquals(c, kept))
            )
        )
        {
            ops.Add(Drop(after, c.Name));
        }

        DiffColumns(before, after, ops, unsupported);

        // Added constraints.
        foreach (
            var c in after.Constraints.Where(c =>
                !beforeCons.ContainsKey(c.Name) && !renamed.ContainsValue(c.Name)
            )
        )
        {
            ops.Add(Addition(after, c));
        }

        // Changed constraints (same name, different definition) come back once their columns are there.
        foreach (var c in after.Constraints.Where(c => beforeCons.ContainsKey(c.Name)))
        {
            if (!ConstraintEquals(beforeCons[c.Name], c))
            {
                ops.Add(Addition(after, c));
            }
        }
    }

    // A name longer than PostgreSQL keeps was recorded before the generator shortened names, and the database holds
    // it cut. The constraint that says the same under a name that fits is that one, and is renamed, not made again.
    private static Dictionary<string, string> CutNameRenames(
        TableSnapshot before,
        TableSnapshot after
    )
    {
        var renamed = new Dictionary<string, string>(StringComparer.Ordinal);

        var added = after
            .Constraints.Where(x => before.Constraints.All(b => b.Name != x.Name))
            .ToList();

        foreach (
            var old in before.Constraints.Where(x =>
                x.References is null
                && Encoding.UTF8.GetByteCount(x.Name) > PostgreSqlNameBytes
                && after.Constraints.All(a => a.Name != x.Name)
            )
        )
        {
            var same = added.FirstOrDefault(x =>
                Encoding.UTF8.GetByteCount(x.Name) <= PostgreSqlNameBytes
                && ConstraintEquals(old, x)
            );

            if (same is not null)
            {
                renamed[old.Name] = same.Name;
                added.Remove(same);
            }
        }

        return renamed;
    }

    private static void DiffColumns(
        TableSnapshot before,
        TableSnapshot after,
        List<MigrationOperation> ops,
        List<UnsupportedChange> unsupported
    )
    {
        var beforeCols = Index(before.Columns, c => c.Name);
        var afterCols = Index(after.Columns, c => c.Name);

        // Added columns.
        foreach (var c in after.Columns.Where(c => !beforeCols.ContainsKey(c.Name)))
        {
            ops.Add(
                new AddColumnOperation(after.Schema, after.Name, c)
                {
                    IsNameExplicit = after.IsNameExplicit,
                }
            );
        }

        // Changed columns → unsupported (no safe data-preserving alter in the prototype).
        foreach (var c in after.Columns.Where(c => beforeCols.ContainsKey(c.Name)))
        {
            if (beforeCols[c.Name] != c)
            {
                unsupported.Add(
                    new UnsupportedChange(
                        $"Column '{after.Name}.{c.Name}' changed (type/nullability/default/PK). "
                            + "Alterations are not auto-generated in this prototype; handle manually."
                    )
                );
            }
        }

        // Dropped columns (destructive).
        foreach (var c in before.Columns.Where(c => !afterCols.ContainsKey(c.Name)))
        {
            ops.Add(
                new DropColumnOperation(after.Schema, after.Name, c.Name)
                {
                    IsNameExplicit = after.IsNameExplicit,
                }
            );
        }
    }

    // Structural equality: ConstraintSnapshot carries a list (Columns), so the record's reference-based
    // default equality is insufficient — compare kind, check expression, and the column sequence.
    private static bool ConstraintEquals(ConstraintSnapshot a, ConstraintSnapshot b) =>
        SameKind(a.Kind, b.Kind)
        && string.Equals(a.CheckSql, b.CheckSql, StringComparison.Ordinal)
        && Unmarked(a.References) == Unmarked(b.References)
        && a.Columns.SequenceEqual(b.Columns, StringComparer.Ordinal);

    // A regex recorded before it had its own kind is a Check that holds the pattern, and is the same constraint.
    private static bool SameKind(ConstraintSnapshotKind before, ConstraintSnapshotKind after) =>
        before == after
        || (before == ConstraintSnapshotKind.Check && after == ConstraintSnapshotKind.Regex);

    private static IEnumerable<(TableSnapshot Table, ConstraintSnapshot Constraint)> ForeignKeys(
        SchemaSnapshot snapshot
    ) =>
        snapshot.Tables.SelectMany(
            t => t.Constraints.Where(c => c.References is not null),
            (t, c) => (t, c)
        );

    // What makes a foreign key the same one: where it is, what it is called and what it connects.
    private static ((string, string), string, ForeignKeyTarget, string) Identity(
        (TableSnapshot Table, ConstraintSnapshot Constraint) x
    ) =>
        (
            Key(x.Table),
            x.Constraint.Name,
            Unmarked(x.Constraint.References)!,
            x.Constraint.Columns[0]
        );

    // Where db("…") gave the name is not part of what a foreign key connects: a snapshot from before 027 does not say.
    private static ForeignKeyTarget? Unmarked(ForeignKeyTarget? target) =>
        target is null ? null : target with { IsNameExplicit = false };

    private static AddConstraintOperation Addition(
        TableSnapshot table,
        ConstraintSnapshot constraint
    ) => new(table.Schema, table.Name, constraint) { IsNameExplicit = table.IsNameExplicit };

    private static DropConstraintOperation Drop(TableSnapshot table, string constraint) =>
        new(table.Schema, table.Name, constraint) { IsNameExplicit = table.IsNameExplicit };

    // Not one text: db("…") may give a schema or a table a name with a dot.
    private static (string, string) Key(TableSnapshot t) => (t.Schema ?? "", t.Name);

    // Build a name→item lookup that tolerates duplicate keys (last wins) instead of throwing like
    // ToDictionary. A well-formed snapshot has unique names; this only guards against a malformed input
    // (e.g. two same-named auto constraints) crashing the diff with a cryptic ArgumentException.
    private static Dictionary<TKey, T> Index<T, TKey>(
        IReadOnlyList<T> items,
        Func<T, TKey> keySelector
    )
        where TKey : notnull
    {
        var dict = new Dictionary<TKey, T>();
        foreach (var item in items)
        {
            dict[keySelector(item)] = item;
        }

        return dict;
    }
}
