using Goodb.Migrations.Changes;
using Goodb.Migrations.Changes.PostgreSql;
using Goodb.SourceGeneration.Ir;

namespace Goodb.Migrations.Translation.PostgreSql;

/// <summary>
/// The foreign keys that the database has at one point of the migrations. Those that a statement brings are added later
/// (031, "Order"), so that the schema of a state does not say which are there.
/// </summary>
internal sealed class ForeignKeysInDatabase
{
    private Dictionary<MemberKey, PhysicalForeignKey> _keys = [];

    /// <summary>
    /// Writes the drop of each key that cannot stay through a unit, gives the renames of those that stay, and follows
    /// them.
    /// </summary>
    public void Follow(
        IReadOnlyDictionary<int, PhysicalTable> before,
        IReadOnlyDictionary<int, PhysicalTable> after,
        IReadOnlyDictionary<int, ColumnComparison> columns,
        MemberOrigins origins,
        OrderedChanges changes,
        List<PendingRename> renames
    )
    {
        var next = new Dictionary<MemberKey, PhysicalForeignKey>();

        foreach (
            var (key, inDatabase) in _keys.OrderBy(x => x.Key.Entity).ThenBy(x => x.Key.Member)
        )
        {
            var table = after.GetValueOrDefault(key.Entity);

            var member = table?.References.FirstOrDefault(x =>
                origins.Before(new(key.Entity, x)) == key.Member
            );

            var wanted = table?.ForeignKeys.FirstOrDefault(x => x.Member == member);

            if (
                table is null
                || member is null
                || (wanted is not null && wanted.TargetId != inDatabase.TargetId)
                || (wanted is not null && !HasTheColumnsOf(wanted, inDatabase, key.Entity, columns))
                || (wanted is not null && !HasTheRuleOf(wanted, inDatabase, key.Entity, columns))
                || Retypes(columns, key.Entity, member)
                || inDatabase.SharedMembers.Any(x => Retypes(columns, key.Entity, x))
                || inDatabase.TargetMembers.Any(x => Retypes(columns, inDatabase.TargetId, x))
            )
            {
                changes.Add(
                    ChangePhase.DroppedForeignKeys,
                    new DropForeignKey(before[key.Entity].Table, inDatabase.Definition)
                );

                continue;
            }

            if (
                wanted is not null
                && wanted.Definition.CheckTime != inDatabase.Definition.CheckTime
            )
            {
                changes.Add(
                    ChangePhase.DroppedForeignKeys,
                    new RetimeForeignKey(
                        before[key.Entity].Table,
                        inDatabase.Definition,
                        wanted.Definition.CheckTime
                    )
                );
            }

            // A target that is between two modules leaves the key as it is.
            next[new(key.Entity, member)] =
                wanted
                ?? inDatabase with
                {
                    Member = member,
                    Definition = AsRenamed(inDatabase, key.Entity, columns) with
                    {
                        References =
                            after.GetValueOrDefault(inDatabase.TargetId)?.Table
                            ?? inDatabase.Definition.References,
                    },
                };

            if (wanted is not null && wanted.Definition.Name != inDatabase.Definition.Name)
            {
                renames.Add(RenameOf(table.Table, wanted.Definition, inDatabase.Definition.Name));
            }
        }

        _keys = next;
    }

    /// <summary>The additions of the keys that the tables are to have and the database does not.</summary>
    public IEnumerable<DatabaseChange> Missing(IEnumerable<PhysicalTable> tables)
    {
        var all = tables.ToList();

        var forced = all.Where(x => x.Declared.Policies.Any(p => p.IsForced))
            .Select(x => x.Table)
            .ToHashSet();

        foreach (var table in all)
        {
            foreach (var key in table.ForeignKeys)
            {
                if (_keys.TryAdd(new(table.Id, key.Member), key))
                {
                    var forcedTables = new[] { table.Table, key.Definition.References }
                        .Where(forced.Contains)
                        .Distinct()
                        .OrderBy(x => x.Schema, StringComparer.Ordinal)
                        .ThenBy(x => x.Name, StringComparer.Ordinal)
                        .ToList();

                    yield return new AddForeignKey(table.Table, key.Definition)
                    {
                        ForcedTables = forcedTables,
                    };
                }
            }
        }
    }

    /// <summary>
    /// Takes it that the database has every key of the tables and no other, as after SQL that a person wrote: what it
    /// did to the keys that were there is its own. A key that waits for its reference to fit again (040) is one of
    /// those of its table when the database had it before; one that was never there is not.
    /// </summary>
    /// <param name="tables">The tables afterwards.</param>
    /// <param name="origins">What each member was called before.</param>
    public void Take(IEnumerable<PhysicalTable> tables, MemberOrigins origins)
    {
        var had = new Dictionary<MemberKey, PhysicalForeignKey>(_keys);
        _keys.Clear();

        foreach (var table in tables)
        {
            Take(table);
            KeepAwaited(table, had, origins);
        }
    }

    /// <summary>Takes it that the database has every key of that table and no other of it.</summary>
    public void Take(PhysicalTable table)
    {
        Forget(table.Id);

        foreach (var key in table.ForeignKeys)
        {
            _keys[new(table.Id, key.Member)] = key;
        }
    }

    /// <summary>Stops following the keys of the table of that entity, which is no longer of the project.</summary>
    public void Forget(int entity)
    {
        foreach (var key in _keys.Keys.Where(x => x.Entity == entity).ToList())
        {
            _keys.Remove(key);
        }
    }

    // It stays as the database holds it, so that a later statement drops it under the name that it has there. Where the
    // SQL gave its columns other names, it is taken as what the schema says, as every other key is.
    private void KeepAwaited(
        PhysicalTable table,
        Dictionary<MemberKey, PhysicalForeignKey> had,
        MemberOrigins origins
    )
    {
        foreach (var key in table.AwaitedForeignKeys)
        {
            if (
                origins.Before(new(table.Id, key.Member)) is { } was
                && had.TryGetValue(new(table.Id, was), out var inDatabase)
                && inDatabase.TargetId == key.TargetId
            )
            {
                _keys[new(table.Id, key.Member)] = inDatabase with
                {
                    Member = key.Member,
                    SharedMembers = key.SharedMembers,
                    TargetMembers = key.TargetMembers,
                    Definition = inDatabase.Definition.Columns.SequenceEqual(key.Definition.Columns)
                        ? inDatabase.Definition with
                        {
                            References = key.Definition.References,
                        }
                        : key.Definition,
                };
            }
        }
    }

    // The key under the names that its columns have by now, which it is found by.
    private static ForeignKeyDef AsRenamed(
        PhysicalForeignKey inDatabase,
        int owner,
        IReadOnlyDictionary<int, ColumnComparison> columns
    ) =>
        inDatabase.Definition with
        {
            Columns = new([
                .. inDatabase.Definition.Columns.Select(x => new ForeignKeyColumn(
                    Renamed(columns, owner, x.Column),
                    Renamed(columns, inDatabase.TargetId, x.Referenced)
                )),
            ]),
            SetNullColumns = new([
                .. inDatabase.Definition.SetNullColumns.Select(x => Renamed(columns, owner, x)),
            ]),
        };

    // Whether the key that is wanted is over the columns of the one that is there, under the names they have by now.
    private static bool HasTheColumnsOf(
        PhysicalForeignKey wanted,
        PhysicalForeignKey inDatabase,
        int owner,
        IReadOnlyDictionary<int, ColumnComparison> columns
    ) =>
        wanted
            .Definition.Columns.Select(x => (x.Column, x.Referenced))
            .SequenceEqual(
                inDatabase.Definition.Columns.Select(x =>
                    (
                        Renamed(columns, owner, x.Column),
                        Renamed(columns, inDatabase.TargetId, x.Referenced)
                    )
                )
            );

    private static bool HasTheRuleOf(
        PhysicalForeignKey wanted,
        PhysicalForeignKey inDatabase,
        int owner,
        IReadOnlyDictionary<int, ColumnComparison> columns
    ) =>
        wanted.Definition.DeleteRule == inDatabase.Definition.DeleteRule
        && wanted.Definition.SetNullColumns.SequenceEqual(
            inDatabase.Definition.SetNullColumns.Select(x => Renamed(columns, owner, x))
        );

    private static string Renamed(
        IReadOnlyDictionary<int, ColumnComparison> columns,
        int entity,
        string column
    ) =>
        columns.TryGetValue(entity, out var comparison)
            ? comparison.Renames.GetValueOrDefault(column, column)
            : column;

    private static bool Retypes(
        IReadOnlyDictionary<int, ColumnComparison> columns,
        int entity,
        string member
    ) => columns.TryGetValue(entity, out var comparison) && comparison.Retypes(member);

    private static PendingRename RenameOf(TableRef table, ForeignKeyDef key, string from) =>
        new(
            table,
            from,
            key.Name,
            IsIndex: false,
            (was, now) => new RenameForeignKey(table, key with { Name = was }, now)
        );
}
