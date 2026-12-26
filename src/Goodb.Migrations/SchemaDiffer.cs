using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Abstractions.Migrations;
using Goodb.SourceGeneration.Schema;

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
            ops.Add(Drop(x.Table, x.Constraint.Name));
        }

        var beforeTables = Index(before.Tables, Identity);
        var afterTables = Index(after.Tables, Identity);

        var changes = after
            .Tables.Where(t => beforeTables.ContainsKey(Identity(t)))
            .Select(t => TableChange.Between(beforeTables[Identity(t)], t))
            .ToList();

        // Whatever gives a name up runs before anything takes one: the names of indexes are those of the whole
        // schema, so a constraint of one table may pass to another, or to the table an entity is renamed to.
        foreach (var change in changes)
        {
            DropConstraints(change, ops);
        }

        // Dropped tables (destructive), stable order.
        foreach (var t in before.Tables.Where(t => !afterTables.ContainsKey(Identity(t))))
        {
            var table = QualifiedTableName.Of(t);

            ops.Add(
                new DropTableOperation(table.Schema, table.Name)
                {
                    IsNameExplicit = table.IsExplicit,
                }
            );
        }

        RenameConstraints(changes, ops);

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

        // Created tables (stable order).
        foreach (var t in after.Tables.Where(t => !beforeTables.ContainsKey(Identity(t))))
        {
            ops.Add(new CreateTableOperation(t));
        }

        unsupported.AddRange(PassedTables(before, after, changes));

        // Altered tables present in both: column + constraint diffs.
        foreach (var change in changes)
        {
            DiffTable(change, ops, unsupported);
        }

        return new SchemaDiff(ops, unsupported);
    }

    // A table that passes to another entity keeps its rows, which are then read as that entity.
    private static IEnumerable<UnsupportedChange> PassedTables(
        SchemaSnapshot before,
        SchemaSnapshot after,
        IReadOnlyList<TableChange> changes
    )
    {
        var entitiesBefore = Names(before.Tables.Select(t => t.Entity));
        var entitiesAfter = Names(after.Tables.Select(t => t.Entity));

        return changes
            .Where(x => PassedOn(x.Before.Entity, x.After.Entity, entitiesBefore, entitiesAfter))
            .Select(x => new UnsupportedChange(
                $"Table '{x.After.Name}' held entity '{x.Before.Entity}' and now holds entity "
                    + $"'{x.After.Entity}': the rows of '{x.Before.Entity}' would be read as '{x.After.Entity}'. "
                    + $"If '{x.After.Entity}' is '{x.Before.Entity}' renamed, the database needs no change; otherwise "
                    + "move the data by hand, or undo the change of the table names."
            ));
    }

    // A column that passes to another member keeps what it holds, which is then read as something else.
    private static IEnumerable<UnsupportedChange> PassedColumns(
        TableSnapshot before,
        TableSnapshot after
    )
    {
        var membersBefore = Names(before.Columns.Select(c => c.Member));
        var membersAfter = Names(after.Columns.Select(c => c.Member));
        var columnsBefore = Index(before.Columns, c => c.Name);

        return after
            .Columns.Where(c => columnsBefore.ContainsKey(c.Name))
            .Select(c => (Before: columnsBefore[c.Name], After: c))
            .Where(x => PassedOn(x.Before.Member, x.After.Member, membersBefore, membersAfter))
            .Select(x => new UnsupportedChange(
                $"Column '{after.Name}.{x.After.Name}' held member '{x.Before.Member}' and now holds member "
                    + $"'{x.After.Member}': what its rows hold would be read as '{x.After.Member}'. "
                    + $"If '{x.After.Member}' is '{x.Before.Member}' renamed, the database needs no change; otherwise "
                    + "move the data by hand, or undo the change of the column names."
            ));
    }

    // Whether what a table or a column held gave its place to another. A name that is gone, in favour of one that was
    // not there, is a rename, or cannot be told from one. A snapshot without the names says nothing.
    private static bool PassedOn(
        string? old,
        string? now,
        HashSet<string> namesBefore,
        HashSet<string> namesAfter
    ) =>
        old is not null
        && now is not null
        && old != now
        && (namesBefore.Contains(now) || namesAfter.Contains(old));

    private static HashSet<string> Names(IEnumerable<string?> names) =>
        new(names.OfType<string>(), StringComparer.Ordinal);

    // Removed and changed constraints (destructive) go before the columns: PostgreSQL drops a constraint together
    // with its column, and then has none to drop. Foreign keys are dropped before anything else.
    private static void DropConstraints(TableChange change, List<MigrationOperation> ops)
    {
        var dropped = change
            .DeclaredBefore.Where(c =>
                c.References is null
                && !change.Renamed.ContainsKey(c.Name)
                && (
                    !change.ConstraintsAfter.TryGetValue(c.Name, out var kept)
                    || !ConstraintEquals(c, kept)
                )
            )
            .ToList();

        ops.AddRange(
            dropped.Select(c => Drop(change.After, c.Name) with { IsPrimaryKey = IsKey(c) })
        );

        DropRepeated(change, dropped, ops);
    }

    // What repeated a constraint that goes or changes its name goes too, where the database has it as its own, unless
    // the schema now has it as a constraint of its own. So does one whose name the schema gives to something else.
    private static void DropRepeated(
        TableChange change,
        IReadOnlyList<ConstraintSnapshot> dropped,
        List<MigrationOperation> ops
    )
    {
        var touched = new HashSet<string>(
            dropped
                .Concat(change.DeclaredBefore.Where(c => change.Renamed.ContainsKey(c.Name)))
                .Where(c => c.References is null && c.Kind != ConstraintSnapshotKind.Check)
                .Select(DeclaredConstraints.Columns),
            StringComparer.Ordinal
        );

        ops.AddRange(
            change
                .RepeatedBefore.Where(c =>
                    change.Redefines(c)
                    || (
                        touched.Contains(DeclaredConstraints.Columns(c))
                        && !change.ConstraintsAfter.ContainsKey(c.Name)
                    )
                )
                .Select(c => Drop(change.After, c.Name) with { IsRepeatedUnique = true })
        );
    }

    // A key that stays may bear in the database the name of a unique constraint that repeated it. It takes its own back
    // when the schema gives that name to something else.
    private static IEnumerable<RenameConstraintOperation> KeysThatTakeTheirNameBack(
        TableChange change
    )
    {
        var redefined = change.RepeatedBefore.Where(change.Redefines).ToList();

        return change
            .DeclaredBefore.Where(key =>
                IsKey(key)
                && change.ConstraintsAfter.ContainsKey(key.Name)
                && redefined.Any(c => c.Columns.SequenceEqual(key.Columns))
            )
            .Select(key => Rename(change.After, key.Name, key.Name) with { IsPrimaryKey = true });
    }

    private static bool IsKey(ConstraintSnapshot constraint) =>
        constraint.Kind == ConstraintSnapshotKind.PrimaryKey;

    // A name may pass from one constraint to another, as two keys that exchange theirs. A constraint whose name is
    // taken steps aside under a name of its own first, so that the one that takes it finds it free. So does a key that
    // takes its own name back, since the one it bears may be taken too.
    private static void RenameConstraints(
        IReadOnlyList<TableChange> changes,
        List<MigrationOperation> ops
    )
    {
        var renames = changes
            .SelectMany(
                change => change.Renamed,
                (change, x) =>
                    Rename(change.After, x.Key, x.Value) with
                    {
                        IsPrimaryKey = IsKey(change.ConstraintsBefore[x.Key]),
                    }
            )
            .Concat(changes.SelectMany(KeysThatTakeTheirNameBack))
            .ToList();

        var taken = new HashSet<(string?, string)>(
            renames.Select(x => (x.Schema, ConstraintNames.AsStored(x.NewName)))
        );

        bool StepsAside(RenameConstraintOperation x) =>
            taken.Contains((x.Schema, ConstraintNames.AsStored(x.ConstraintName)));

        var last = new List<RenameConstraintOperation>();

        foreach (var x in renames.Where(StepsAside))
        {
            var aside = $"goodb_renaming_{last.Count + 1}";

            ops.Add(x with { NewName = aside });
            last.Add(x with { ConstraintName = aside });
        }

        ops.AddRange(renames.Where(x => !StepsAside(x)));
        ops.AddRange(last);
    }

    private static void DiffTable(
        TableChange change,
        List<MigrationOperation> ops,
        List<UnsupportedChange> unsupported
    )
    {
        var (before, after) = (change.Before, change.After);
        var beforeCons = change.ConstraintsBefore;

        DiffColumns(before, after, ops, unsupported);

        // Added constraints.
        foreach (
            var c in change.DeclaredAfter.Where(c =>
                !beforeCons.ContainsKey(c.Name)
                && !change.Renamed.ContainsValue(c.Name)
                && !change.ComesWithItsColumn(c)
            )
        )
        {
            ops.Add(Addition(after, c) with { IsRepeatedUnique = change.WasRepeated(c) });
        }

        // Changed constraints (same name, different definition) come back once their columns are there.
        foreach (
            var c in change.DeclaredAfter.Where(c =>
                beforeCons.ContainsKey(c.Name) && !change.ComesWithItsColumn(c)
            )
        )
        {
            if (!ConstraintEquals(beforeCons[c.Name], c))
            {
                ops.Add(Addition(after, c));
            }
        }
    }

    // Constraints that keep what they say under another name, and are renamed rather than made again. A key is one,
    // which the foreign keys that refer to it depend on. So is a constraint recorded before the generator shortened
    // names: the database holds its long name cut. One that repeated another until now is not a new name.
    private static Dictionary<string, string> Renames(
        IReadOnlyList<ConstraintSnapshot> before,
        IReadOnlyList<ConstraintSnapshot> repeatedBefore,
        IReadOnlyList<ConstraintSnapshot> after
    )
    {
        var renamed = new Dictionary<string, string>(StringComparer.Ordinal);

        var added = after
            .Where(x => before.All(b => b.Name != x.Name) && !Lists(repeatedBefore, x))
            .ToList();

        foreach (
            var old in before.Where(x => x.References is null && after.All(a => a.Name != x.Name))
        )
        {
            var isKey = old.Kind == ConstraintSnapshotKind.PrimaryKey;

            if (!isKey && ConstraintNames.Fits(old.Name))
            {
                continue;
            }

            var same = added.FirstOrDefault(x =>
                (isKey || ConstraintNames.Fits(x.Name)) && ConstraintEquals(old, x)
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
            var table = QualifiedTableName.Of(after);

            ops.Add(
                new AddColumnOperation(table.Schema, table.Name, c)
                {
                    IsNameExplicit = table.IsExplicit,
                }
            );
        }

        unsupported.AddRange(PassedColumns(before, after));

        // A changed default destroys nothing. Other changes → unsupported (no safe data-preserving alter in the
        // prototype).
        foreach (var c in after.Columns.Where(c => beforeCols.ContainsKey(c.Name)))
        {
            // Whether it is the key is compared with the constraints, and whose it is was compared above.
            var old = beforeCols[c.Name] with
            {
                PrimaryKey = c.PrimaryKey,
                Member = c.Member,
            };

            if (old != c && old with { Default = c.Default } == c)
            {
                var table = QualifiedTableName.Of(after);

                ops.Add(
                    new SetDefaultOperation(table.Schema, table.Name, c.Name, SetDefaultOf(c))
                    {
                        IsNameExplicit = table.IsExplicit,
                    }
                );
            }
            else if (old != c)
            {
                unsupported.Add(
                    new UnsupportedChange(
                        $"Column '{after.Name}.{c.Name}' changed (type/nullability/default/generated). "
                            + "Alterations are not auto-generated in this prototype; handle manually."
                    )
                );
            }
        }

        // Dropped columns (destructive).
        foreach (var c in before.Columns.Where(c => !afterCols.ContainsKey(c.Name)))
        {
            var table = QualifiedTableName.Of(after);

            ops.Add(
                new DropColumnOperation(table.Schema, table.Name, c.Name)
                {
                    IsNameExplicit = table.IsExplicit,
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

    private static bool Lists(
        IReadOnlyList<ConstraintSnapshot> constraints,
        ConstraintSnapshot constraint
    ) => constraints.Any(x => x.Name == constraint.Name && ConstraintEquals(x, constraint));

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
            Identity(x.Table),
            x.Constraint.Name,
            Unmarked(x.Constraint.References)!,
            string.Join(",", x.Constraint.Columns)
        );

    // Where @table gave the name is not part of what a foreign key connects: a snapshot from before 027 does not say.
    private static ForeignKeyTarget? Unmarked(ForeignKeyTarget? target) =>
        target is null ? null : target with { IsNameExplicit = false };

    private static AddConstraintOperation Addition(
        TableSnapshot snapshot,
        ConstraintSnapshot constraint
    )
    {
        var table = QualifiedTableName.Of(snapshot);

        return new(table.Schema, table.Name, constraint) { IsNameExplicit = table.IsExplicit };
    }

    private static RenameConstraintOperation Rename(
        TableSnapshot snapshot,
        string constraint,
        string newName
    )
    {
        var table = QualifiedTableName.Of(snapshot);

        return new(table.Schema, table.Name, constraint, newName)
        {
            IsNameExplicit = table.IsExplicit,
        };
    }

    private static DropConstraintOperation Drop(TableSnapshot snapshot, string constraint)
    {
        var table = QualifiedTableName.Of(snapshot);

        return new(table.Schema, table.Name, constraint) { IsNameExplicit = table.IsExplicit };
    }

    // Not one text: @table may give a schema or a table a name with a dot.
    private static (string, string) Identity(TableSnapshot table) =>
        QualifiedTableName.Of(table).Identity;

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

    // A table that is in both schemas, with the constraints it has in the database before and after.
    private sealed record TableChange(
        TableSnapshot Before,
        TableSnapshot After,
        IReadOnlyList<ConstraintSnapshot> DeclaredBefore,
        IReadOnlyList<ConstraintSnapshot> DeclaredAfter,
        IReadOnlyList<ConstraintSnapshot> RepeatedBefore,
        Dictionary<string, ConstraintSnapshot> ConstraintsBefore,
        Dictionary<string, ConstraintSnapshot> ConstraintsAfter,
        Dictionary<string, string> Renamed
    )
    {
        public static TableChange Between(TableSnapshot before, TableSnapshot after)
        {
            var declaredBefore = DeclaredConstraints.Of(before);
            var declaredAfter = DeclaredConstraints.Of(after);
            var repeatedBefore = DeclaredConstraints.Repeated(before);

            return new TableChange(
                before,
                after,
                declaredBefore,
                declaredAfter,
                repeatedBefore,
                Index(declaredBefore, c => c.Name),
                Index(declaredAfter, c => c.Name),
                Renames(declaredBefore, repeatedBefore, declaredAfter)
            );
        }

        // Whether the schema gives the name of a constraint to something else.
        public bool Redefines(ConstraintSnapshot constraint) =>
            ConstraintsAfter.TryGetValue(constraint.Name, out var now)
            && !ConstraintEquals(constraint, now);

        // Whether the constraint repeated another until now, so that the database may have it already.
        public bool WasRepeated(ConstraintSnapshot constraint) => Lists(RepeatedBefore, constraint);

        // A column added as the key declares its key itself.
        public bool ComesWithItsColumn(ConstraintSnapshot constraint) =>
            constraint.Kind == ConstraintSnapshotKind.PrimaryKey
            && After.Columns.Any(x =>
                x.PrimaryKey
                && x.Name == constraint.Columns[0]
                && Before.Columns.All(b => b.Name != x.Name)
            );
    }

    // Only PostgreSQL runs a change of default, and it keeps a 'Uuid' in a text in lower case (044).
    private static string? SetDefaultOf(ColumnSnapshot column) =>
        column is { ColumnType: not null, DslType: "Uuid" }
            ? column.Default?.ToLowerInvariant()
            : column.Default;
}
