using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Views;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The names that the tables of a database take, and ORM032 for two things that would have one of them: every
/// constraint counts in the names of its table, and tables, unique constraints and primary keys also share the names
/// of their schema. A database refuses the second one, or <c>IF NOT EXISTS</c> leaves it out without a word. Names are
/// compared as PostgreSQL keeps them and without regard to the case of letters, as SQLite does; schemas are
/// compared exactly. SQLite has one set of names for every table and index of the database. A project of SQLite alone
/// has that set, of whole names, and the names of the constraints of each table (095). What is added under one owner can
/// be taken out again.
/// </summary>
/// <param name="database">Where the schema has to run (077).</param>
/// <param name="runsOnPostgreSql">
/// Whether PostgreSQL may create the tables, which takes one foreign key of a name in a table. SQLite takes two.
/// </param>
internal sealed class RelationNames(TargetDatabase database, bool runsOnPostgreSql)
{
    // No database schema has this name, so it stands for the names of a SQLite database.
    private const string SqliteNames = "\0sqlite";

    private readonly Dictionary<NameKey, List<Relation>> _taken = new(NameKeyComparer.Instance);
    private readonly Dictionary<int, List<(NameKey Key, Relation Relation)>> _byOwner = [];

    /// <summary>Takes the names of the table of an entity, and says which of them another thing has.</summary>
    public IReadOnlyList<DiagnosticInfo> Add(
        int owner,
        EntityModel entity,
        CreateTableStatement table
    ) => [.. Named(owner, entity, table).SelectMany(Take)];

    /// <summary>
    /// Takes the names of a view and of its indexes, which PostgreSQL has in the schema with those of the tables (099).
    /// </summary>
    /// <returns>What another thing has of them, as <see cref="Add"/> says it.</returns>
    public IReadOnlyList<DiagnosticInfo> AddView(int owner, ResolvedView view)
    {
        var entity = view.Model.Name;

        Relation Of(string name, string definition, string said) =>
            new(owner, name, definition, said, RelationScope.Schema, view.Model, view.Name)
            {
                Database = DatabaseName.PostgreSql,
                IsIndex = true,
            };

        return
        [
            .. view
                .Indexes.Select(
                    (x, i) => Of(x.Name, $"view index {view.Name} {i}", $"an index of '{entity}'")
                )
                .Prepend(Of(view.Name.Name, $"view {view.Name}", $"the view '{entity}'"))
                .SelectMany(Take),
        ];
    }

    /// <summary>Takes the name of a <c>unique</c> that stays over the columns of a kept member.</summary>
    /// <returns>What another thing has of it, as <see cref="Add"/> says it.</returns>
    public IReadOnlyList<DiagnosticInfo> ReserveUniqueOverKeptColumn(
        int owner,
        TableRef table,
        string name,
        IEnumerable<string> columns,
        string description
    ) =>
        Reserve(
            owner,
            table,
            name,
            RelationScope.TableAndSchema,
            NameCoverage.UniqueOver(columns),
            description,
            database: null
        );

    /// <summary>
    /// Takes the names that the table of a kept entity has, which no statement would create, each as a thing of its
    /// own. Its references are columns by then, so the constraints come from the declaration and not from a lowered
    /// table. A kept table has no foreign key.
    /// </summary>
    /// <returns>What another thing has of them, as <see cref="Add"/> says it.</returns>
    public IReadOnlyList<DiagnosticInfo> ReserveKeptTable(
        int owner,
        TableRef table,
        string entity,
        bool hasPrimaryColumn,
        IReadOnlyList<KeptConstraint> constraints,
        IEnumerable<IndexDef> indexes
    )
    {
        var problems = new List<DiagnosticInfo>(
            Reserve(
                owner,
                table,
                table.Name,
                RelationScope.Schema,
                NameCoverage.Table,
                $"the table of the kept '{entity}'",
                database: null,
                // Without names of a schema, only the set of SQLite says that the table still has its name.
                sqliteName: database.IsSqliteAlone() ? SqliteRenderer.TableName(table) : null
            )
        );

        var description = $"a constraint of the kept '{entity}'";

        // A key declared as a constraint of the entity has the name that the loop below finds.
        if (HasColumnKey(hasPrimaryColumn, constraints.Select(x => x.Kind)))
        {
            problems.AddRange(
                Reserve(
                    owner,
                    table,
                    ConstraintNames.OfColumnKey(table.Name),
                    ScopeOf(ConstraintIrKind.PrimaryKey),
                    NameCoverage.Key,
                    description,
                    database: null
                )
            );
        }

        foreach (var index in indexes)
        {
            var coverage = NameCoverage.Index(index.Name);
            var definition = $"reserved {table.Schema}.{table.Name} {index.Name} {coverage}";

            var relation = new Relation(
                owner,
                index.Name,
                definition,
                $"{NounOf(index)} of the kept '{entity}'",
                ScopeOf(index),
                null,
                table
            )
            {
                IsIndex = true,
                SqliteName = index.IsPostgreSqlOnly
                    ? null
                    : SqliteRenderer.Instance.IndexName(table, index),
            };

            problems.AddRange(Take(relation));
        }

        foreach (var (kind, name, coverage, database) in constraints)
        {
            problems.AddRange(
                Reserve(owner, table, name, ScopeOf(kind), coverage, description, database)
            );
        }

        return problems;
    }

    /// <summary>Gives back what <paramref name="owner"/> has taken.</summary>
    public void Remove(int owner)
    {
        if (!_byOwner.TryGetValue(owner, out var taken))
        {
            return;
        }

        foreach (var (key, relation) in taken)
        {
            _taken[key].Remove(relation);

            if (_taken[key].Count == 0)
            {
                _taken.Remove(key);
            }
        }

        _byOwner.Remove(owner);
    }

    private List<DiagnosticInfo> Reserve(
        int owner,
        TableRef table,
        string name,
        RelationScope scope,
        NameCoverage coverage,
        string description,
        DatabaseName? database,
        string? sqliteName = null
    )
    {
        var definition = $"reserved {table.Schema}.{table.Name} {name} {coverage}";
        var relation = new Relation(owner, name, definition, description, scope, null, table);

        return [.. Take(relation with { Database = database, SqliteName = sqliteName })];
    }

    private IEnumerable<DiagnosticInfo> Take(Relation named)
    {
        // SQLite has no names to say anything of in a schema that never runs there (077), and PostgreSQL none in one
        // that runs on SQLite alone (095).
        var relation = database switch
        {
            TargetDatabase.PostgreSql => named with
            {
                SqliteName = null,
                IsOnPostgreSqlAlone = true,
            },
            TargetDatabase.Sqlite => named with { IsOnSqliteAlone = true },
            _ => named,
        };

        var keys = relation.Keys().ToList();

        // Every holder, since the first may be of the other database.
        var others = keys.Where(_taken.ContainsKey)
            .SelectMany(x =>
                x.Schema == SqliteNames
                    // Two tables of one name on SQLite are told as that (ORM013), and no index is a table.
                    ? _taken[x].Where(y => y.IsIndex || relation.IsIndex)
                    : _taken[x]
            )
            .Where(x => !x.IsOneWith(relation))
            .ToList();

        // A key written twice is told as that, also where a key to other things has its name: naming it corrects
        // nothing (091).
        var twice = others.FirstOrDefault(relation.IsSameKeyTwice);
        var first = twice ?? others.FirstOrDefault(x => !IsLeftToThePairs(relation, x));

        foreach (var key in keys)
        {
            if (!_taken.TryGetValue(key, out var holders))
            {
                holders = [];
                _taken.Add(key, holders);
            }

            holders.Add(relation);

            if (!_byOwner.TryGetValue(relation.Owner, out var taken))
            {
                taken = [];
                _byOwner.Add(relation.Owner, taken);
            }

            taken.Add((key, relation));
        }

        if (first is not null)
        {
            yield return ProblemOf(relation, first);
        }
    }

    private DiagnosticInfo ProblemOf(Relation named, Relation other)
    {
        if (named.IsSameKeyTwice(other))
        {
            return new DiagnosticInfo(
                DiagnosticDescriptors.RepeatedForeignKey,
                named.Reference?.NameLocation ?? named.Entity?.NameLocation,
                new EquatableArray<string>([
                    named.Name,
                    named.Description,
                    other.Reference!.Name,
                    named.Reference!.Name,
                ])
            );
        }

        if (AreKeysOfOneDerivedName(named, other))
        {
            return new DiagnosticInfo(
                DiagnosticDescriptors.RepeatedForeignKeyName,
                named.Reference?.NameLocation ?? named.Entity?.NameLocation,
                new EquatableArray<string>([
                    named.Name,
                    other.DescriptionByReference,
                    named.DescriptionByReference,
                    AdviceToName(named, other),
                ])
            );
        }

        return new DiagnosticInfo(
            DiagnosticDescriptors.RepeatedRelationName,
            named.Entity?.NameLocation,
            new EquatableArray<string>([named.Name, other.Description, named.Description])
        );
    }

    // Keys over other columns whose names merely read alike are told as any two things, and so are two whose names
    // are both written: they have '@foreign_key' already.
    private bool AreKeysOfOneDerivedName(Relation named, Relation other) =>
        runsOnPostgreSql
        && !(named.IsWritten && other.IsWritten)
        && named.ForeignKeyColumns is { } over
        && over == other.ForeignKeyColumns;

    // A name on a key that is written twice is ORM625. With one such key on each side there is none to name, and
    // each is told as a key written twice.
    private bool IsLeftToThePairs(Relation named, Relation other) =>
        named.HasTwin && other.HasTwin && AreKeysOfOneDerivedName(named, other);

    // Tables first, so that a constraint named like a table is the one reported.
    private IEnumerable<Relation> Named(int owner, EntityModel entity, CreateTableStatement table)
    {
        var name = table.Table.Name;
        var constraints = table.TableConstraints ?? [];
        var description = $"a constraint of '{entity.Name}'";

        // Entities of one name may be in two modules that share a database schema, so a definition names the table.
        var storedName = ConstraintNames.AsKept(name, database);
        var ownTable = $"{table.Table.Schema}.{storedName}";

        Relation Of(string relationName, string definition, string said, RelationScope scope) =>
            new(owner, relationName, definition, said, scope, entity, table.Table);

        yield return Of(
            name,
            $"table {ownTable}",
            $"the table of '{entity.Name}'",
            RelationScope.Schema
        ) with
        {
            SqliteName = SqliteRenderer.TableName(table.Table),
        };

        if (HasColumnKey(table.Columns.Any(x => x.PrimaryKey), constraints.Select(x => x.Kind)))
        {
            yield return Of(
                ConstraintNames.OfColumnKey(name),
                $"key {ownTable}",
                $"the primary key of '{entity.Name}'",
                ScopeOf(ConstraintIrKind.PrimaryKey)
            );
        }

        for (var i = 0; i < constraints.Count; i++)
        {
            var constraint = constraints[i];

            var relation = constraint.Kind switch
            {
                // The same index twice is one index.
                ConstraintIrKind.Unique => Of(
                    constraint.Name,
                    $"unique {ownTable} {string.Join(",", constraint.Columns)}",
                    description,
                    ScopeOf(constraint.Kind)
                ),
                ConstraintIrKind.PrimaryKey => Of(
                    constraint.Name,
                    $"key {ownTable}",
                    description,
                    ScopeOf(constraint.Kind)
                ),
                _ => Of(
                    constraint.Name,
                    $"check {ownTable} {i}",
                    description,
                    ScopeOf(constraint.Kind)
                ),
            };

            yield return relation with
            {
                IsWritten = constraint.IsNameWritten,
                Database = constraint.Database,
            };
        }

        foreach (var index in table.Indexes)
        {
            yield return Of(
                index.Name,
                $"index {ownTable} {IndexDefinitions.Described(index)}",
                $"{NounOf(index)} of '{entity.Name}'",
                ScopeOf(index)
            ) with
            {
                IsWritten = index.IsNameWritten,
                SqliteName = index.IsPostgreSqlOnly
                    ? null
                    : SqliteRenderer.Instance.IndexName(table.Table, index),
                IsIndex = true,
            };
        }

        foreach (var relation in ForeignKeysOf(owner, entity, table, ownTable))
        {
            yield return relation;
        }
    }

    private List<Relation> ForeignKeysOf(
        int owner,
        EntityModel entity,
        CreateTableStatement table,
        string ownTable
    )
    {
        // A column that two members hold is ORM013: until it is corrected, the keys of its table are not told apart.
        var countsEach = runsOnPostgreSql && HasEachColumnOnce(table);

        // The table has one key for each of these references, in their order (ForeignKeys.Of).
        var keys = (table.ForeignKeys ?? [])
            .Zip(EntityColumns.ToOne(entity), (key, reference) => Of(key, reference))
            .ToList();

        return
        [
            .. keys.Select(
                (x, i) => x with { HasTwin = keys.Where((_, j) => i != j).Any(x.IsSameKeyTwice) }
            ),
        ];

        Relation Of(ForeignKeyDef key, ReferenceModel reference)
        {
            var columns = string.Join(",", key.Columns.Select(x => x.Column));

            var target = key.IsNameWritten
                ? $" to {key.References.Schema}.{key.References.Name}"
                : "";

            // Where PostgreSQL may run, keys that refer to other things are two, and the same key twice is told by
            // its owner (IsSameKeyTwice). Elsewhere two keys over the same columns are one unless a name is written.
            var definition = countsEach
                ? $"foreign key {ownTable} {columns} to {key.References.Schema}.{key.References.Name} {string.Join(",", key.Columns.Select(x => x.Referenced))}"
                : $"foreign key {ownTable} {columns}{target}";

            var overColumns = $"over '{columns}' to '{key.References.Name}'";

            return new Relation(
                owner,
                key.Name,
                definition,
                $"the foreign key of '{entity.Name}' {overColumns}",
                RelationScope.Table,
                entity,
                table.Table
            )
            {
                Reference = reference,
                DescriptionByReference =
                    $"the foreign key of '{entity.Name}.{reference.Name}' {overColumns}",
                IsWritten = key.IsNameWritten,
                ForeignKeyColumns = columns,
                IsCountedKey = countsEach,
            };
        }
    }

    // What to do with '@foreign_key': a name on a reference that has a twin would be ORM625.
    private static string AdviceToName(Relation named, Relation other)
    {
        if (!named.HasTwin && !other.HasTwin)
        {
            return "name one of them";
        }

        var alone = named.HasTwin ? other : named;

        return alone.IsWritten
            ? $"give '{alone.Reference!.Name}' another name"
            : $"name '{alone.Reference!.Name}'";
    }

    private static bool HasEachColumnOnce(CreateTableStatement table) =>
        table.Columns.Select(x => x.Name).Distinct(SqliteNameComparer.Instance).Count()
        == table.Columns.Count;

    // A key that the column declares has a name of its own, unless a constraint of the table is the key.
    private static bool HasColumnKey(
        bool hasPrimaryColumn,
        IEnumerable<ConstraintIrKind> constraints
    ) => hasPrimaryColumn && constraints.All(x => x != ConstraintIrKind.PrimaryKey);

    // A key and a 'unique' are indexes, whose names are those of the schema too.
    private static RelationScope ScopeOf(ConstraintIrKind kind) =>
        kind is ConstraintIrKind.Unique or ConstraintIrKind.PrimaryKey
            ? RelationScope.TableAndSchema
            : RelationScope.Table;

    // A rule of periods is a constraint of its table and an index of the schema, as a key is (108).
    private static RelationScope ScopeOf(IndexDef index) =>
        index.Period is null ? RelationScope.Schema : RelationScope.TableAndSchema;

    private static string NounOf(IndexDef index) =>
        index.Period is null ? "an index" : "a 'no_overlap'";

    [System.Flags]
    private enum RelationScope
    {
        Table = 1,
        Schema = 2,
        TableAndSchema = Table | Schema,
    }

    // A name in a schema, or in a table of one.
    private readonly record struct NameKey(string Schema, string? Table, string Name);

    private sealed class NameKeyComparer : IEqualityComparer<NameKey>
    {
        public static readonly NameKeyComparer Instance = new();

        public bool Equals(NameKey x, NameKey y) =>
            x.Schema == y.Schema
            && SqliteNameComparer.Instance.Equals(x.Table, y.Table)
            && SqliteNameComparer.Instance.Equals(x.Name, y.Name);

        public int GetHashCode(NameKey key) => SqliteNameComparer.Instance.GetHashCode(key.Name);
    }

    // A reserved name has no entity: it is never one with another.
    private sealed record Relation(
        int Owner,
        string Name,
        string Definition,
        string Description,
        RelationScope Scope,
        EntityModel? Entity,
        TableRef Table
    )
    {
        public bool IsWritten { get; init; }

        // The one database that has it, or none for every one.
        public DatabaseName? Database { get; init; }

        public bool IsIndex { get; init; }

        /// <summary>The reference that a foreign key is of, and null for anything else.</summary>
        public ReferenceModel? Reference { get; init; }

        /// <summary>A foreign key as the one of its reference, and what anything else is described as.</summary>
        public string DescriptionByReference { get; init; } = Description;

        /// <summary>Whether another reference of the entity is the same foreign key (<see cref="IsSameKeyTwice"/>).</summary>
        public bool HasTwin { get; init; }

        /// <summary>The columns of a foreign key, and null for anything else.</summary>
        public string? ForeignKeyColumns { get; init; }

        /// <summary>A foreign key that PostgreSQL counts, whose definition says all that it refers to.</summary>
        public bool IsCountedKey { get; init; }

        /// <summary>The name in the one set of names of SQLite, for a table and for an index.</summary>
        public string? SqliteName { get; init; }

        public bool IsOnPostgreSqlAlone { get; init; }

        public bool IsOnSqliteAlone { get; init; }

        // What the name has to be alone in.
        public IEnumerable<NameKey> Keys()
        {
            var schema = Kept(Table.Schema!);

            // A 'postgres::index' of a project of SQLite alone is in no set of SQLite; its name is still its own.
            var hasSchemaNames = !IsOnSqliteAlone || (IsIndex && SqliteName is null);

            if (Scope.HasFlag(RelationScope.Schema) && hasSchemaNames)
            {
                yield return new NameKey(schema, Table: null, Kept(Name));
            }

            // Goodb tells the constraints of a table by name, as far as PostgreSQL keeps one, on either database.
            if (Scope.HasFlag(RelationScope.Table))
            {
                yield return new NameKey(schema, Kept(Table.Name), ConstraintNames.AsStored(Name));
            }

            if (SqliteName is { } onSqlite)
            {
                yield return new NameKey(SqliteNames, Table: null, onSqlite);
            }
        }

        // Whether the two need no report: they are one thing, no database has both, or two entities are one table,
        // which is ORM013 and so is all that follows from it. Two names written alike are otherwise always two.
        public bool IsOneWith(Relation other) =>
            (Database is { } mine && other.Database is { } theirs && mine != theirs)
            || (
                Definition == other.Definition
                && !(IsWritten && other.IsWritten)
                && !IsSameKeyTwice(other)
            )
            || (
                Owner != other.Owner
                && Entity is not null
                && other.Entity is not null
                && IsOfTheTableOf(other)
            );

        // Two references of one entity with one derived name and one definition, which PostgreSQL creates once. A
        // written name over the same columns is ORM625 (091).
        public bool IsSameKeyTwice(Relation other) =>
            IsCountedKey
            && Owner == other.Owner
            && Definition == other.Definition
            && !IsWritten
            && !other.IsWritten;

        // The name of a table alone does not say it: SQLite keeps those of two schemas apart by a prefix.
        private bool IsOfTheTableOf(Relation other) =>
            IsOnPostgreSqlAlone
                ? IsNamedLikeTheTableOf(other) && !MeetsOnPostgreSql(other)
                : SqliteNameComparer.Instance.Equals(
                    SqliteRenderer.TableName(Table),
                    SqliteRenderer.TableName(other.Table)
                ) || IsNamedLikeTheTableOf(other);

        private bool IsNamedLikeTheTableOf(Relation other) =>
            Kept(Table.Schema!) == Kept(other.Table.Schema!)
            && SqliteNameComparer.Instance.Equals(Kept(Table.Name), Kept(other.Table.Name));

        // What the databases of the project keep of a name: SQLite keeps the whole of it.
        private string Kept(string name) => IsOnSqliteAlone ? name : ConstraintNames.AsStored(name);

        // Two tables whose names differ in case are two on PostgreSQL alone, and what is derived from their names
        // differs in case too. One name that both write is still one name of their schema.
        private bool MeetsOnPostgreSql(Relation other) =>
            TableKeys.OnPostgreSql(Table) != TableKeys.OnPostgreSql(other.Table)
            && Scope.HasFlag(RelationScope.Schema)
            && other.Scope.HasFlag(RelationScope.Schema)
            && ConstraintNames.AsStored(Name) == ConstraintNames.AsStored(other.Name);
    }
}

/// <summary>A constraint of a table that is not created, as far as its name goes.</summary>
internal readonly record struct KeptConstraint(
    ConstraintIrKind Kind,
    string Name,
    NameCoverage Coverage,
    DatabaseName? Database
);
