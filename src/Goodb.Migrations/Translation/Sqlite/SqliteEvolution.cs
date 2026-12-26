using Goodb.Migrations.Changes;
using Goodb.Migrations.Changes.Sqlite;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Translation.Sqlite;

/// <inheritdoc cref="IDatabaseEvolution"/>
/// <remarks>
/// SQLite declares a foreign key with its table, also one whose target comes later, so that nothing is put off. A
/// module is part of the name of its tables: there is no schema to create.
/// </remarks>
internal sealed class SqliteEvolution : IDatabaseEvolution
{
    private const string Aside = "goodb_aside_table_";

    // The tables that the database has, by what their entity is.
    private readonly Dictionary<int, SqliteShape> _tables = [];

    public UnitChanges Change(
        ReplayUnit unit,
        IReadOnlyList<PhysicalTable> before,
        IReadOnlyList<PhysicalTable> after
    )
    {
        var origins = MemberOrigins.Of(unit);
        var will = after.ToDictionary(x => x.Id);
        var dropped = _tables.Keys.Where(x => !will.ContainsKey(x)).Order().ToList();
        var changes = new List<DatabaseChange>(dropped.Select(x => Drop(x)));
        var staying = after.Where(x => _tables.ContainsKey(x.Id)).ToList();
        changes.AddRange(Renames(staying));

        // A table without a column is none to SQLite: a later statement of the file gives it one.
        var created = after
            .Where(x => !_tables.ContainsKey(x.Id) && x.Columns.Count > 0)
            .Select(SqliteShape.Of)
            .ToList();

        changes.AddRange(created.Select(x => new CreateTable(x.Statement)));

        foreach (var table in staying)
        {
            var (change, shape, problem) = Alter(_tables[table.Id], table, will, origins);

            if (problem is not null)
            {
                return new UnitChanges(changes, problem);
            }

            changes.Add(change!);
            _tables[table.Id] = shape!;
        }

        foreach (var shape in created)
        {
            _tables[shape.Table.Id] = shape;
        }

        return new UnitChanges(changes, null);
    }

    // SQLite has no extensions.
    public IReadOnlyList<DatabaseChange> Extend(
        ExtensionStatement statement,
        SchemaState before,
        IReadOnlyList<string> laterSchemas
    ) => [];

    public IReadOnlyList<DatabaseChange> PutOff(IReadOnlyList<PhysicalTable> tables) => [];

    public void TakeAsMade(SchemaState state, IReadOnlyList<PhysicalTable> tables)
    {
        _tables.Clear();

        foreach (var table in tables.Where(x => x.Columns.Count > 0))
        {
            _tables[table.Id] = SqliteShape.Of(table);
        }
    }

    private DropSqliteTable Drop(int table)
    {
        _tables.Remove(table, out var shape);

        return new DropSqliteTable(shape!.Statement);
    }

    // A table takes a name that another one gives up, or its own in other letters, by way of one aside.
    private IEnumerable<DatabaseChange> Renames(IReadOnlyList<PhysicalTable> staying)
    {
        var moving = staying
            .Select(x =>
                (
                    From: SqliteRenderer.TableName(_tables[x.Id].Table.Table),
                    To: SqliteRenderer.TableName(x.Table),
                    x.Table.Schema
                )
            )
            .Where(x => x.From != x.To)
            .ToList();

        var held = _tables
            .Values.Select(x => SqliteRenderer.TableName(x.Table.Table))
            .ToHashSet(SqliteNameComparer.Instance);

        if (!moving.Any(x => held.Contains(x.To)))
        {
            return moving.Select(x => new RenameSqliteTable(x.From, x.To, x.Schema));
        }

        return
        [
            .. moving.Select((x, i) => new RenameSqliteTable(x.From, Aside + i, x.Schema)),
            .. moving.Select((x, i) => new RenameSqliteTable(Aside + i, x.To, x.Schema)),
        ];
    }

    // What one table is to become, or why there is no SQL for it.
    private static (DatabaseChange? Change, SqliteShape? Shape, string? Problem) Alter(
        SqliteShape was,
        PhysicalTable table,
        IReadOnlyDictionary<int, PhysicalTable> will,
        MemberOrigins origins
    )
    {
        var pairs = table
            .Columns.Select(x =>
                (
                    Before: origins.Before(new(table.Id, x.Member)) is { } member
                        ? was.Table.Column(member)
                        : null,
                    After: x
                )
            )
            .ToList();

        if (ProblemOf(was.Table, table, pairs, origins) is { } problem)
        {
            return (null, null, problem);
        }

        var shape = new SqliteShape(table, KeysOf(was, table, will, origins));

        var columns = pairs
            .Select(x => new SqliteColumn(
                x.Before?.Definition.Name,
                x.After.Definition,
                origins.Fill(new(table.Id, x.After.Member), x.After.Definition.DslType.Name)
            ))
            .Concat(
                was.Table.Columns.Where(x => pairs.All(y => y.Before != x))
                    .Select(x => new SqliteColumn(x.Definition.Name, null, null))
            )
            .ToList();

        var removed = origins
            .RemovedByName.Where(x => x.Entity == table.Id)
            .Select(x => x.Name)
            .ToList();

        var change = new AlterSqliteTable(
            AsItIsNow(was, table, will, origins),
            shape.Statement,
            columns,
            removed
        );

        return (change, shape, null);
    }

    private static string? ProblemOf(
        PhysicalTable before,
        PhysicalTable after,
        IReadOnlyList<(PhysicalColumn? Before, PhysicalColumn After)> pairs,
        MemberOrigins origins
    )
    {
        var keyWas = after.KeyMembers.Select(x => origins.Before(new(after.Id, x)) ?? "");

        if (!keyWas.SequenceEqual(before.KeyMembers))
        {
            return $"the primary key of \"{after.Table.Name}\" changes; write it with 'declare'";
        }

        foreach (var (old, column) in pairs)
        {
            var definition = column.Definition;

            if (old is null)
            {
                if (definition.PrimaryKey || definition.IsGenerated)
                {
                    return $"'{column.Member}' is a key or is numbered by the database; write it with 'declare'";
                }

                continue;
            }

            if (old.Definition.IsGenerated != definition.IsGenerated)
            {
                return $"'{column.Member}' gains or loses '@generated'; write it with 'declare'";
            }

            var (from, to) = (old.Definition.DslType.Name, definition.DslType.Name);

            if (from != to && !TypeWidening.Allows(from, to))
            {
                return $"'{column.Member}' does not widen from {from} to {to}; write it with 'declare'";
            }
        }

        return null;
    }

    // The keys that the table has after the unit. One whose target is between two modules stays as it is.
    private static List<PhysicalForeignKey> KeysOf(
        SqliteShape was,
        PhysicalTable table,
        IReadOnlyDictionary<int, PhysicalTable> will,
        MemberOrigins origins
    )
    {
        var wanted = SqliteShape.Of(table).Keys.ToList();

        foreach (var key in was.Keys)
        {
            var member = table.References.FirstOrDefault(x =>
                origins.Before(new(table.Id, x)) == key.Member
            );

            if (
                member is null
                || wanted.Any(x => x.Member == member)
                || !will.TryGetValue(key.TargetId, out var target)
                || table.Column(member) is not { } column
            )
            {
                continue;
            }

            wanted.Add(
                key with
                {
                    Member = member,
                    Definition = key.Definition with
                    {
                        Column = column.Definition.Name,
                        References = target.Table,
                    },
                }
            );
        }

        return wanted;
    }

    // The table as the database has it, in the names that the tables have once they are renamed. SQLite rewrites what
    // refers to a table or a column that is renamed.
    private static CreateTableStatement AsItIsNow(
        SqliteShape was,
        PhysicalTable table,
        IReadOnlyDictionary<int, PhysicalTable> will,
        MemberOrigins origins
    )
    {
        var statement = was.Statement;

        var keys = was.Keys.Select(x =>
        {
            if (!will.TryGetValue(x.TargetId, out var target))
            {
                return x.Definition;
            }

            var referred = target.Columns.FirstOrDefault(y =>
                origins.Before(new(target.Id, y.Member)) == x.TargetMember
            );

            return x.Definition with
            {
                References = target.Table,
                ReferencedColumn = referred?.Definition.Name ?? x.Definition.ReferencedColumn,
            };
        });

        return statement with
        {
            Table = table.Table,
            ForeignKeys = [.. keys],
        };
    }
}
