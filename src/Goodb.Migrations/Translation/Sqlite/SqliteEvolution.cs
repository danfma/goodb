using Goodb.Migrations.Changes;
using Goodb.Migrations.Changes.Sqlite;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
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

    private static readonly IReadOnlyDictionary<string, string> NoRenames =
        new Dictionary<string, string>();

    // The tables that the database has, by what their entity is.
    private readonly Dictionary<int, SqliteShape> _tables = [];

    // The tables are taken as they become also when there is no SQL: a person may record the migration without running it,
    // and those that come after it start from there.
    public UnitChanges Change(
        ReplayUnit unit,
        IReadOnlyList<PhysicalTable> before,
        IReadOnlyList<PhysicalTable> after
    )
    {
        var origins = MemberOrigins.Of(unit);
        var will = after.ToDictionary(x => x.Id);
        var dropped = _tables.Keys.Where(x => !will.ContainsKey(x)).Order().ToList();
        var staying = after.Where(x => _tables.ContainsKey(x.Id)).ToList();

        // A table without a column is none to SQLite: a later statement of the file gives it one.
        var created = after
            .Where(x => !_tables.ContainsKey(x.Id) && x.Columns.Count > 0)
            .Select(SqliteShape.Of)
            .ToList();

        if (UnheldSetNullColumnsOf(created.Select(x => x.Table)) is { } unheldCreated)
        {
            TakeAsMade(unit, after);

            return new UnitChanges([], unheldCreated);
        }

        // An index that goes may be over a column that goes, and may hold a name that another is to take.
        var indexes = staying
            .Select(x => SqliteIndexes.Of(_tables[x.Id].Table, x, origins))
            .ToList();

        var changes = new List<DatabaseChange>(indexes.SelectMany(x => x.Dropped));
        changes.AddRange(dropped.Select(x => Drop(x)));
        changes.AddRange(Renames(staying));

        var targets = Targets(will, origins);
        changes.AddRange(created.Select(x => new CreateTable(WithNamesOfNow(x, targets))));

        foreach (var table in staying)
        {
            var (change, shape, problem) = Alter(_tables[table.Id], table, targets, origins);

            if (problem is not null)
            {
                TakeAsMade(unit, after);

                return new UnitChanges(changes, problem);
            }

            changes.Add(change!);
            _tables[table.Id] = shape!;
            targets[table.Id] = targets[table.Id] with { IsAltered = true };
        }

        foreach (var shape in created)
        {
            _tables[shape.Table.Id] = shape;
        }

        changes.AddRange(created.SelectMany(x => SqliteIndexes.All(x.Table)));
        changes.AddRange(indexes.SelectMany(x => x.Created));

        return new UnitChanges(changes, UnheldPolicyOf(before, after));
    }

    // SQLite has no extensions.
    public IReadOnlyList<DatabaseChange> Extend(
        ExtensionStatement statement,
        SchemaState before,
        IReadOnlyList<string> laterSchemas
    ) => [];

    public IReadOnlyList<DatabaseChange> PutOff(IReadOnlyList<PhysicalTable> tables) => [];

    public void TakeAsMade(ReplayUnit unit, IReadOnlyList<PhysicalTable> tables)
    {
        var origins = MemberOrigins.Of(unit);
        var before = _tables.ToDictionary(x => x.Key, x => x.Value);
        _tables.Clear();

        foreach (var table in tables.Where(x => x.Columns.Count > 0))
        {
            before.TryGetValue(table.Id, out var was);
            _tables[table.Id] = SqliteShape.Made(table, was, origins);
        }
    }

    public IReadOnlyList<DatabaseChange> TakeAsStated(PhysicalTable table)
    {
        _tables.Remove(table.Id);

        if (table.Columns.Count > 0)
        {
            _tables[table.Id] = SqliteShape.Of(table);
        }

        // It has no policies to say of a table.
        return [];
    }

    public void Forget(int entity) => _tables.Remove(entity);

    // SQLite has no row level security: a table whose policy has to hold everywhere would be open to every row.
    // Only the change that brings the policy is refused, not every one after it.
    private static string? UnheldPolicyOf(
        IReadOnlyList<PhysicalTable> before,
        IReadOnlyList<PhysicalTable> after
    )
    {
        var known = before.Where(HasPolicyOfEveryDatabase).Select(x => x.Id).ToHashSet();

        var guarded = after.FirstOrDefault(x =>
            HasPolicyOfEveryDatabase(x) && !known.Contains(x.Id)
        );

        return guarded is null
            ? null
            : $"\"{guarded.Table.Name}\" has a '@policy', which SQLite cannot hold; write "
                + "'@postgres::policy' if SQLite may keep its rows without it";
    }

    private static bool HasPolicyOfEveryDatabase(PhysicalTable table) =>
        table.Declared.Policies.Any(x => x.HoldsEverywhere);

    // SQLite has no column-scoped ON DELETE SET NULL (col) (077, 084).
    private static string? UnheldSetNullColumnsOf(IEnumerable<PhysicalTable> tables)
    {
        foreach (var table in tables)
        {
            foreach (var key in table.ForeignKeys)
            {
                if (key.Definition.SetNullColumns.Count > 0)
                {
                    return $"\"{table.Table.Name}\" has '@when_deleted(null)' on '{key.Member}' with shared columns "
                        + "('ON DELETE SET NULL (...)'), which SQLite does not support; set "
                        + $"<{TargetDatabases.PropertyName}>PostgreSql</{TargetDatabases.PropertyName}> "
                        + "for PostgreSQL alone";
                }
            }
        }

        return null;
    }

    // CreateTableStatement holds list properties compared by reference, so compare SQLite-relevant contents directly
    // without rendering foreign keys (which throws for PostgreSQL-only column-scoped SET NULL).
    private static bool SameStatement(CreateTableStatement before, CreateTableStatement after) =>
        before.Table == after.Table
        && SameColumns(before.Columns, after.Columns)
        && SameConstraints(before.TableConstraints ?? [], after.TableConstraints ?? [])
        && (before.ForeignKeys ?? []).SequenceEqual(after.ForeignKeys ?? []);

    private static bool SameColumns(
        IReadOnlyList<ColumnDef> before,
        IReadOnlyList<ColumnDef> after
    ) =>
        before.Count == after.Count
        && before
            .Zip(after)
            .All(x =>
                SqliteRenderer.Instance.ColumnDefinition(x.First, tableKey: null)
                == SqliteRenderer.Instance.ColumnDefinition(x.Second, tableKey: null)
            );

    private static bool SameConstraints(
        IReadOnlyList<ConstraintDef> before,
        IReadOnlyList<ConstraintDef> after
    ) =>
        before.Count == after.Count
        && before
            .Zip(after)
            .All(x =>
                x.First.Kind == x.Second.Kind
                && x.First.Name == x.Second.Name
                && x.First.IsNameWritten == x.Second.IsNameWritten
                && x.First.Database == x.Second.Database
                && x.First.Columns.SequenceEqual(x.Second.Columns)
                && SqliteRenderer.Instance.ConstraintDefinition(x.First)
                    == SqliteRenderer.Instance.ConstraintDefinition(x.Second)
            );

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

    // What each table is to be, and the new names of the columns that a key may refer to.
    private Dictionary<int, Target> Targets(
        IReadOnlyDictionary<int, PhysicalTable> will,
        MemberOrigins origins
    ) =>
        will.ToDictionary(
            x => x.Key,
            x => new Target(
                x.Value,
                _tables.TryGetValue(x.Key, out var was)
                    ? RenamesOf(ColumnPair.Of(was.Table, x.Value, origins))
                    : NoRenames,
                IsAltered: false
            )
        );

    // The new name of each column that stays, by the old one.
    private static Dictionary<string, string> RenamesOf(IReadOnlyList<ColumnPair> pairs) =>
        pairs.ToDictionary(x => x.Before.Definition.Name, x => x.After.Definition.Name);

    // What one table is to become, or why there is no SQL for it.
    private static (DatabaseChange? Change, SqliteShape? Shape, string? Problem) Alter(
        SqliteShape was,
        PhysicalTable table,
        IReadOnlyDictionary<int, Target> targets,
        MemberOrigins origins
    )
    {
        var pairs = ColumnPair.Of(was.Table, table, origins);

        if (ProblemOf(was.Table, table, pairs, origins) is { } problem)
        {
            return (null, null, problem);
        }

        var shape = new SqliteShape(table, KeysOf(was, table, RenamesOf(pairs), targets, origins));

        var columns = table
            .Columns.Select(x => new SqliteColumn(
                pairs.FirstOrDefault(y => y.After == x)?.Before.Definition.Name,
                x.Definition,
                origins.Fill(new(table.Id, x.Member), x.Definition.DslType.Name)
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

        var again = SqlWrittenAgain.Of(table, origins);

        var beforeStatement = AsItIsNow(was, table, targets);
        var afterStatement = WithNamesOfNow(shape, targets);

        var isTableChanged =
            !SameStatement(beforeStatement, afterStatement)
            || removed.Count > 0
            || columns.Any(x => x.Before != x.After?.Name || x.Fill is not null)
            || (was.Statement.TableConstraints ?? []).Any(x =>
                x.IsIn(DatabaseName.Sqlite) && again.Holds(x)
            );

        if (isTableChanged && UnheldSetNullColumnsOf([table, was.Table]) is { } unheldSetNull)
        {
            return (null, null, unheldSetNull);
        }

        var change = new AlterSqliteTable(
            beforeStatement,
            KeysInDatabase(was, targets),
            afterStatement,
            columns,
            removed
        )
        {
            ChecksWrittenAgain =
            [
                .. (was.Statement.TableConstraints ?? [])
                    .Where(x => x.IsIn(DatabaseName.Sqlite) && again.Holds(x))
                    .Select(x => x.Name),
            ],
        };

        return (change, shape, null);
    }

    private static string? ProblemOf(
        PhysicalTable before,
        PhysicalTable after,
        IReadOnlyList<ColumnPair> pairs,
        MemberOrigins origins
    ) =>
        UnwritableChange.OfTheKey(before, after, origins)
        ?? UnwritableChange.OfTheMembers(before, after, pairs, origins)
        ?? pairs.Select(UnwritableChange.OfAColumn).FirstOrDefault(x => x is not null)
        ?? after
            .Columns.Where(x => pairs.All(y => y.After != x))
            .Select(UnwritableChange.OfANewColumn)
            .FirstOrDefault(x => x is not null);

    // The keys that the table has after the unit. One whose target is between two modules
    // is kept, under the new names of what it refers to.
    private static List<PhysicalForeignKey> KeysOf(
        SqliteShape was,
        PhysicalTable table,
        Dictionary<string, string> renames,
        IReadOnlyDictionary<int, Target> targets,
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
                || !targets.TryGetValue(key.TargetId, out var target)
                || !key.Definition.Columns.All(x => renames.ContainsKey(x.Column))
            )
            {
                continue;
            }

            var referring = Referring(key.Definition, target, target.Renames);

            wanted.Add(
                key with
                {
                    Member = member,
                    Definition = referring with
                    {
                        Columns = new EquatableArray<ForeignKeyColumn>([
                            .. referring.Columns.Select(x => x with { Column = renames[x.Column] }),
                        ]),
                    },
                }
            );
        }

        return wanted;
    }

    // The table as it was, with what its keys refer to under the names of when it is altered. Its own columns have their
    // new names by then: a rebuild renames them first.
    private static CreateTableStatement AsItIsNow(
        SqliteShape was,
        PhysicalTable table,
        IReadOnlyDictionary<int, Target> targets
    ) =>
        was.Statement with
        {
            Table = table.Table,
            ForeignKeys = ReferringNow(
                was.Keys,
                targets,
                x => x.IsAltered || x.Table.Id == table.Id
            ),
        };

    // The keys as the statement of the table says them before anything of it is altered.
    private static List<ForeignKeyDef> KeysInDatabase(
        SqliteShape was,
        IReadOnlyDictionary<int, Target> targets
    ) => ReferringNow(was.Keys, targets, x => x.IsAltered);

    // Every table is renamed before the first is altered, and a column when its table is.
    private static List<ForeignKeyDef> ReferringNow(
        IReadOnlyList<PhysicalForeignKey> keys,
        IReadOnlyDictionary<int, Target> targets,
        Func<Target, bool> isRenamed
    ) =>
        [
            .. keys.Select(x =>
                targets.TryGetValue(x.TargetId, out var target)
                    ? Referring(
                        x.Definition,
                        target,
                        isRenamed(target) ? target.Renames : NoRenames
                    )
                    : x.Definition
            ),
        ];

    // The table as it is to be, whose keys say the old name of a column that is renamed later: SQLite rewrites them then,
    // and a name of the end would be rewritten too where names are exchanged.
    private static CreateTableStatement WithNamesOfNow(
        SqliteShape shape,
        IReadOnlyDictionary<int, Target> targets
    ) =>
        shape.Statement with
        {
            ForeignKeys =
            [
                .. shape.Keys.Select(x =>
                    targets.TryGetValue(x.TargetId, out var target)
                    && !target.IsAltered
                    && target.Table.Id != shape.Table.Id
                        ? Referring(x.Definition, target, target.FormerNames)
                        : x.Definition
                ),
            ],
        };

    private static ForeignKeyDef Referring(
        ForeignKeyDef key,
        Target target,
        IReadOnlyDictionary<string, string> names
    ) =>
        key with
        {
            References = target.Table.Table,
            Columns = new EquatableArray<ForeignKeyColumn>([
                .. key.Columns.Select(x =>
                    x with
                    {
                        Referenced = names.GetValueOrDefault(x.Referenced, x.Referenced),
                    }
                ),
            ]),
        };

    // A table that a key may refer to: what it is to be, the new names of its columns, and whether it has them.
    private sealed record Target(
        PhysicalTable Table,
        IReadOnlyDictionary<string, string> Renames,
        bool IsAltered
    )
    {
        public IReadOnlyDictionary<string, string> FormerNames { get; } =
            Renames.ToDictionary(x => x.Value, x => x.Key);
    }
}
