using Goodb.Migrations.Changes;
using Goodb.Migrations.Changes.PostgreSql;
using Goodb.SourceGeneration.Ir;

namespace Goodb.Migrations.Translation.PostgreSql;

/// <summary>What takes the tables of a database from what they were to what they are to be.</summary>
internal static class TableComparison
{
    private const string Aside = "goodb_aside_table_";

    /// <summary>Writes the changes, or says why there is no SQL for one of them.</summary>
    public static string? Write(
        IReadOnlyList<PhysicalTable> before,
        IReadOnlyList<PhysicalTable> after,
        MemberOrigins origins,
        IReadOnlySet<int> elsewhere,
        ForeignKeysInDatabase foreignKeys,
        OrderedChanges changes
    )
    {
        var was = before.ToDictionary(x => x.Id);
        var will = after.ToDictionary(x => x.Id);

        var matched = after
            .Where(x => was.ContainsKey(x.Id))
            .Select(x => (Before: was[x.Id], After: x))
            .ToList();

        var columns = matched.ToDictionary(
            x => x.After.Id,
            x => new ColumnComparison(x.Before, x.After, origins)
        );

        var renames = new List<PendingRename>();
        foreignKeys.Follow(was, will, columns, origins, changes, renames);

        foreach (var table in before.Where(x => !will.ContainsKey(x.Id)))
        {
            // The policy of the table of a collection reads the table of its owner, which could not be dropped
            // under it (048).
            foreach (var policy in table.Declared.Policies.Where(x => x.Condition is OwnerRowExpr))
            {
                changes.Add(
                    ChangePhase.DroppedPolicies,
                    new DropPolicy(table.Table, policy.Name, isReplaced: false)
                );
            }

            changes.Add(ChangePhase.DroppedTables, new DropTable(table.Table));
        }

        var tables = matched.Select(x => (From: x.Before.Table, To: x.After.Table)).ToList();

        // Before the moves: an index keeps its name, which has to be free in the schema that its table goes to,
        // and any constraint index whose former name a moved or renamed table will take must be put aside first.
        var freed = matched
            .Select(x => SettingIndexesAside(x, matched, columns[x.After.Id], changes))
            .ToList();

        // The names of indexes in each schema that a table is in, before it moves or after.
        var indexNames = freed
            .SelectMany(x =>
                IndexComparison
                    .IndexNamesOf(x.Before)
                    .SelectMany(name =>
                        new[] { (x.Before.Table.Schema, name), (x.After.Table.Schema, name) }
                    )
            )
            .ToHashSet();

        Move(tables, indexNames, changes);

        foreach (var (from, to) in matched)
        {
            PolicyComparison.Write(from, to, columns[to.Id], elsewhere.Contains(to.Id), changes);
        }

        var indexes = new IndexComparison(
            IndexComparison.NamesOf(before, after),
            after.Select(x => (x.Table.Schema, x.Table.Name)).ToHashSet(),
            changes
        );

        var problem = WriteEach(freed, columns, origins, changes, renames);

        // By the tables as they were before any name of a constraint was put aside.
        foreach (var (from, to) in matched)
        {
            indexes.Write(from, to, columns[to.Id], origins);
        }

        foreach (var change in DerivedNames.InOrder(renames))
        {
            changes.Add(ChangePhase.RenamedConstraints, change);
        }

        foreach (var table in after.Where(x => !was.ContainsKey(x.Id)))
        {
            changes.Add(ChangePhase.NewTables, new CreateTable(table.Declared));
            indexes.Create(table);

            foreach (var policy in table.Declared.Policies)
            {
                changes.Add(ChangePhase.AddedPolicies, new AddPolicy(table.Table, policy));
            }
        }

        return problem;
    }

    // Up to the first table with a problem: the changes of a migration that has one never run.
    private static string? WriteEach(
        IReadOnlyList<PreparedTable> tables,
        Dictionary<int, ColumnComparison> columns,
        MemberOrigins origins,
        OrderedChanges changes,
        List<PendingRename> renames
    )
    {
        foreach (var (before, after, aside) in tables)
        {
            var comparison = columns[after.Id];

            var problem =
                comparison.Write(changes)
                ?? ConstraintComparison.Write(
                    before,
                    after,
                    comparison,
                    origins,
                    aside,
                    changes,
                    renames
                );

            if (problem is not null)
            {
                return problem;
            }
        }

        return null;
    }

    // The table as it is once the index names that another table of its new schema has, or that a moved or renamed
    // table will take in its current or destination schema before RenamedConstraints runs, are put aside.
    private static PreparedTable SettingIndexesAside(
        (PhysicalTable Before, PhysicalTable After) table,
        IReadOnlyList<(PhysicalTable Before, PhysicalTable After)> matched,
        ColumnComparison columns,
        OrderedChanges changes
    )
    {
        var (before, after) = table;
        var taken = new HashSet<string>(System.StringComparer.Ordinal);

        if (before.Table.Schema != after.Table.Schema)
        {
            // A table that is there and still has its older name takes it from an index as much as another index does.
            var there = matched
                .Select(x => x.Before)
                .Where(x => x.Id != before.Id && x.Table.Schema == after.Table.Schema)
                .ToList();

            taken.UnionWith(there.SelectMany(IndexComparison.IndexNamesOf));
            taken.UnionWith(there.Select(x => x.Table.Name));
        }

        // MovedTables runs before RenamedConstraints, so a table taking a staying constraint's old name needs it freed.
        taken.UnionWith(
            matched
                .Where(x =>
                    x.Before.Table != x.After.Table
                    && (
                        x.After.Table.Schema == before.Table.Schema
                        || x.After.Table.Schema == after.Table.Schema
                    )
                )
                .Select(x => x.After.Table.Name)
        );

        if (taken.Count == 0)
        {
            return new PreparedTable(before, after, AsideConstraints.Empty);
        }

        var staying = DerivedNames
            .Pair(before.Constraints, after.Constraints, columns.Renames)
            .Pairs.Select(x => x.Before.Name)
            .ToHashSet();

        var aside = new AsideConstraints(
            before
                .Constraints.Where(x =>
                    x.IsIndex() && taken.Contains(x.Name) && staying.Contains(x.Name)
                )
                .Select((x, i) => (x.Name, Aside: $"{Aside}{before.Id}_{i}"))
                .ToDictionary(x => x.Name, x => x.Aside)
        );

        foreach (var constraint in before.Constraints.Where(x => aside.Contains(x.Name)))
        {
            changes.Add(
                ChangePhase.MovedTables,
                new RenameConstraint(before.Table, constraint, aside.AsideOf(constraint.Name))
            );
        }

        var renamed = aside.IsEmpty
            ? before
            : before with
            {
                Constraints = RenameIn(before.Constraints),
                Declared = before.Declared with
                {
                    TableConstraints = before.Declared.TableConstraints is { } declared
                        ? RenameIn(declared)
                        : null,
                },
            };

        return new PreparedTable(renamed, after, aside);

        IReadOnlyList<ConstraintDef> RenameIn(IReadOnlyList<ConstraintDef> constraints) =>
            [
                .. constraints.Select(x =>
                    aside.TryGetAside(x.Name, out var name) ? x with { Name = name } : x
                ),
            ];
    }

    private sealed record PreparedTable(
        PhysicalTable Before,
        PhysicalTable After,
        AsideConstraints Aside
    );

    // A table takes a name that another one gives up, or finds its own in the schema it goes to, by way of one aside.
    // An index is a name of a schema as a table is, so a table does not go to another schema under the name of one.
    private static void Move(
        IReadOnlyList<(TableRef From, TableRef To)> tables,
        HashSet<(string? Schema, string Name)> indexNames,
        OrderedChanges changes
    )
    {
        var moving = tables
            .Where(x => x.From.Schema != x.To.Schema || x.From.Name != x.To.Name)
            .ToList();

        var isInTheWay = moving.Any(x =>
            (x.From.Schema != x.To.Schema && indexNames.Contains((x.To.Schema, x.From.Name)))
            || tables.Any(y =>
                y.From != x.From
                && y.From.Schema == x.To.Schema
                && (y.From.Name == x.To.Name || y.From.Name == x.From.Name)
            )
        );

        if (isInTheWay)
        {
            foreach (var (move, i) in moving.Select((x, i) => (x, i)))
            {
                changes.Add(ChangePhase.MovedTables, new RenameTable(move.From, Aside + i));
            }
        }

        foreach (var (move, i) in moving.Select((x, i) => (x, i)))
        {
            var (source, target) = move;
            var name = isInTheWay ? Aside + i : source.Name;

            if (source.Schema != target.Schema)
            {
                changes.Add(
                    ChangePhase.MovedTables,
                    new MoveTable(source with { Name = name }, target.Schema!)
                );
            }

            if (name != target.Name)
            {
                changes.Add(
                    ChangePhase.MovedTables,
                    new RenameTable(target with { Name = name }, target.Name)
                );
            }
        }
    }
}
