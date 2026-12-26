using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The names that the tables of a database take, and ORM032 for two things that would have one of them: every
/// constraint counts in the names of its table, and tables, unique constraints and primary keys also share the names
/// of their schema. A database refuses the second one, or <c>IF NOT EXISTS</c> leaves it out without a word. Names are
/// compared as PostgreSQL keeps them and without regard to the case of letters, as SQLite does; schemas, which SQLite
/// has none of, are compared exactly. What is added under one owner can be taken out again.
/// </summary>
internal sealed class RelationNames
{
    private readonly Dictionary<NameKey, List<Relation>> _taken = new(NameKeyComparer.Instance);
    private readonly Dictionary<int, List<(NameKey Key, Relation Relation)>> _byOwner = [];

    /// <summary>Takes the names of the table of an entity, and says which of them another thing has.</summary>
    public IReadOnlyList<DiagnosticInfo> Add(
        int owner,
        EntityModel entity,
        CreateTableStatement table
    ) => [.. Named(owner, entity, table).SelectMany(Take)];

    /// <summary>
    /// Takes names that no table that is created holds, as those of a kept table, each as a thing of its own.
    /// </summary>
    /// <returns>What another thing has of them, as <see cref="Add"/> says it.</returns>
    public IReadOnlyList<DiagnosticInfo> Reserve(
        int owner,
        TableRef table,
        string name,
        bool isIndex,
        NameCoverage coverage,
        string description
    )
    {
        var scope = isIndex ? RelationScope.TableAndSchema : RelationScope.Table;

        return Reserve(owner, table, name, scope, coverage, description);
    }

    /// <summary>
    /// Takes the name of a table that is not created, which its constraints may have, as with one that is.
    /// </summary>
    public IReadOnlyList<DiagnosticInfo> ReserveTable(
        int owner,
        TableRef table,
        string description
    ) => Reserve(owner, table, table.Name, RelationScope.Schema, NameCoverage.Table, description);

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
        string description
    )
    {
        var definition = $"reserved {table.Schema}.{table.Name} {name} {coverage}";

        return [.. Take(new Relation(owner, name, definition, description, scope, null, table))];
    }

    private IEnumerable<DiagnosticInfo> Take(Relation relation)
    {
        var keys = relation.Keys().ToList();

        var first = keys.Where(_taken.ContainsKey)
            .Select(x => _taken[x][0])
            .FirstOrDefault(x => !x.IsOneWith(relation));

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
            yield return new DiagnosticInfo(
                DiagnosticDescriptors.RepeatedRelationName,
                relation.Entity?.NameLocation,
                new EquatableArray<string>([relation.Name, first.Description, relation.Description])
            );
        }
    }

    // Tables first, so that a constraint named like a table is the one reported.
    private static IEnumerable<Relation> Named(
        int owner,
        EntityModel entity,
        CreateTableStatement table
    )
    {
        var name = table.Table.Name;
        var constraints = table.TableConstraints ?? [];
        var description = $"a constraint of '{entity.Name}'";

        // Entities of one name may be in two modules that share a database schema, so a definition names the table.
        var ownTable = $"{table.Table.Schema}.{ConstraintNames.AsStored(name)}";

        Relation Of(string relationName, string definition, string said, RelationScope scope) =>
            new(owner, relationName, definition, said, scope, entity, table.Table);

        yield return Of(
            name,
            $"table {ownTable}",
            $"the table of '{entity.Name}'",
            RelationScope.Schema
        );

        if (
            table.Columns.Any(x => x.PrimaryKey)
            && constraints.All(x => x.Kind != ConstraintIrKind.PrimaryKey)
        )
        {
            yield return Of(
                ConstraintNames.OfColumnKey(name),
                $"key {ownTable}",
                $"the primary key of '{entity.Name}'",
                RelationScope.TableAndSchema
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
                    RelationScope.TableAndSchema
                ),
                ConstraintIrKind.PrimaryKey => Of(
                    constraint.Name,
                    $"key {ownTable}",
                    description,
                    RelationScope.TableAndSchema
                ),
                _ => Of(constraint.Name, $"check {ownTable} {i}", description, RelationScope.Table),
            };

            yield return relation with
            {
                IsWritten = constraint.IsNameWritten,
            };
        }

        foreach (var key in table.ForeignKeys ?? [])
        {
            var columns = string.Join(",", key.Columns.Select(x => x.Column));

            yield return Of(
                key.Name,
                $"foreign key {ownTable} {columns}",
                $"the foreign key of '{entity.Name}' over '{columns}'",
                RelationScope.Table
            );
        }
    }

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

        // What the name has to be alone in.
        public IEnumerable<NameKey> Keys()
        {
            var schema = ConstraintNames.AsStored(Table.Schema!);
            var stored = ConstraintNames.AsStored(Name);

            if (Scope.HasFlag(RelationScope.Schema))
            {
                yield return new NameKey(schema, Table: null, stored);
            }

            if (Scope.HasFlag(RelationScope.Table))
            {
                yield return new NameKey(schema, ConstraintNames.AsStored(Table.Name), stored);
            }
        }

        // Whether the two need no report: they are one thing, or two entities are one table, which is ORM013 and so
        // is all that follows from it. Two names written alike are always two.
        public bool IsOneWith(Relation other) =>
            (Definition == other.Definition && !(IsWritten && other.IsWritten))
            || (
                Owner != other.Owner
                && Entity is not null
                && other.Entity is not null
                && SqliteNameComparer.Instance.Equals(
                    ConstraintNames.AsStored(Table.Name),
                    ConstraintNames.AsStored(other.Table.Name)
                )
            );
    }
}
