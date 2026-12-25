using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// ORM032 for two things that would have one name in the database, whichever files declare them: every constraint
/// counts in the names of its table, and tables, unique constraints and primary keys also share the names of their
/// schema. A database refuses the second one, or <c>IF NOT EXISTS</c> leaves it out without a word. Names are compared
/// as PostgreSQL keeps them and without regard to the case of letters, as SQLite does.
/// </summary>
internal static class RelationNameRules
{
    public static IEnumerable<DiagnosticInfo> Problems(
        IEnumerable<SchemaModel> schemas,
        NamingConvention convention
    )
    {
        var relations = EntityDeclarations
            .FirstOfEach(schemas)
            .Where(x => x.IsValid)
            .OrderBy(x => x.FilePath, System.StringComparer.Ordinal)
            .SelectMany(schema => Named(schema, convention));

        var seen = new Dictionary<string, Relation>(SqliteNameComparer.Instance);

        foreach (var relation in relations)
        {
            var keys = relation.Keys().ToList();

            var first = keys.Where(seen.ContainsKey)
                .Select(x => seen[x])
                .FirstOrDefault(x => !x.IsOneWith(relation));

            foreach (var key in keys.Where(x => !seen.ContainsKey(x)))
            {
                seen.Add(key, relation);
            }

            if (first is null)
            {
                continue;
            }

            yield return new DiagnosticInfo(
                DiagnosticDescriptors.RepeatedRelationName,
                relation.Location,
                new EquatableArray<string>([relation.Name, first.Description, relation.Description])
            );
        }
    }

    // A reference only reaches entities of its own file, so each file builds its tables alone.
    private static IEnumerable<Relation> Named(SchemaModel schema, NamingConvention convention)
    {
        var schemaName = NamingConventions.Resolve(schema.ModuleName, null, convention);

        return schema
            .Entities.Where(x => !x.IsAbstract)
            .SelectMany(x =>
                Named(
                    x,
                    EntityBindingEmitter.BuildCreateTable(
                        x,
                        schemaName,
                        convention,
                        schema.Entities
                    )
                )
            );
    }

    // Tables first, so that a constraint named like a table is the one reported.
    private static IEnumerable<Relation> Named(EntityModel entity, CreateTableStatement table)
    {
        var name = table.Table.Name;
        var constraints = table.TableConstraints ?? [];
        var description = $"a constraint of '{entity.Name}'";

        // Entities of one name may be in two modules that share a database schema, so a definition names the table.
        var owner = $"{table.Table.Schema}.{ConstraintNames.AsStored(name)}";

        Relation Of(string relationName, string definition, string said, RelationScope scope) =>
            new(relationName, definition, said, scope, entity, table.Table);

        yield return Of(
            name,
            $"table {owner}",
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
                $"key {owner}",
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
                    $"unique {owner} {string.Join(",", constraint.Columns)}",
                    description,
                    RelationScope.TableAndSchema
                ),
                ConstraintIrKind.PrimaryKey => Of(
                    constraint.Name,
                    $"key {owner}",
                    description,
                    RelationScope.TableAndSchema
                ),
                _ => Of(constraint.Name, $"check {owner} {i}", description, RelationScope.Table),
            };

            yield return relation with
            {
                IsWritten = constraint.IsNameWritten,
            };
        }

        foreach (var key in table.ForeignKeys ?? [])
        {
            yield return Of(
                key.Name,
                $"foreign key {owner} {key.Column}",
                $"the foreign key of '{entity.Name}' over '{key.Column}'",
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

    private sealed record Relation(
        string Name,
        string Definition,
        string Description,
        RelationScope Scope,
        EntityModel Entity,
        TableRef Table
    )
    {
        public bool IsWritten { get; init; }

        public LocationInfo? Location => Entity.NameLocation;

        // What the name has to be alone in.
        public IEnumerable<string> Keys()
        {
            var stored = ConstraintNames.AsStored(Name);

            if (Scope.HasFlag(RelationScope.Schema))
            {
                yield return $"{Table.Schema}\n{stored}";
            }

            if (Scope.HasFlag(RelationScope.Table))
            {
                yield return $"{Table.Schema}\n{ConstraintNames.AsStored(Table.Name)}\n{stored}";
            }
        }

        // Whether the two need no report: they are one thing, or two entities are one table, which is ORM013 and so
        // is all that follows from it. Two names written alike are always two.
        public bool IsOneWith(Relation other) =>
            (Definition == other.Definition && !(IsWritten && other.IsWritten))
            || (
                !ReferenceEquals(Entity, other.Entity)
                && SqliteNameComparer.Instance.Equals(
                    ConstraintNames.AsStored(Table.Name),
                    ConstraintNames.AsStored(other.Table.Name)
                )
            );
    }
}
