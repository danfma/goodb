using System;
using System.Collections.Generic;
using System.Linq;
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

        var beforeCons = Index(before.Constraints, c => c.Name);
        var afterCons = Index(after.Constraints, c => c.Name);

        // Added constraints.
        foreach (var c in after.Constraints.Where(c => !beforeCons.ContainsKey(c.Name)))
        {
            ops.Add(Addition(after, c));
        }

        // Dropped constraints (destructive). Foreign keys are dropped before anything else.
        foreach (
            var c in before.Constraints.Where(c =>
                c.References is null && !afterCons.ContainsKey(c.Name)
            )
        )
        {
            ops.Add(Drop(after, c.Name));
        }

        // Changed constraints (same name, different definition) → drop + re-add.
        foreach (var c in after.Constraints.Where(c => beforeCons.ContainsKey(c.Name)))
        {
            if (!ConstraintEquals(beforeCons[c.Name], c))
            {
                if (beforeCons[c.Name].References is null)
                {
                    ops.Add(Drop(after, c.Name));
                }

                ops.Add(Addition(after, c));
            }
        }
    }

    // Structural equality: ConstraintSnapshot carries a list (Columns), so the record's reference-based
    // default equality is insufficient — compare kind, check expression, and the column sequence.
    private static bool ConstraintEquals(ConstraintSnapshot a, ConstraintSnapshot b) =>
        a.Kind == b.Kind
        && string.Equals(a.CheckSql, b.CheckSql, StringComparison.Ordinal)
        && Unmarked(a.References) == Unmarked(b.References)
        && a.Columns.SequenceEqual(b.Columns, StringComparer.Ordinal);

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
