using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// ORM032 for two things of one module that would have one name in the database: its tables, unique constraints
/// and primary keys share the names of a schema, and the constraints of a table share theirs. A database refuses
/// the second one, or <c>IF NOT EXISTS</c> leaves it out without a word.
/// </summary>
internal static class RelationNameRules
{
    public static IEnumerable<DiagnosticInfo> Problems(
        IEnumerable<SchemaModel> schemas,
        NamingConvention convention
    )
    {
        var names = EntityDeclarations
            .FirstOfEach(schemas)
            .Where(x => x.IsValid)
            .OrderBy(x => x.FilePath, System.StringComparer.Ordinal)
            .SelectMany(schema => Named(schema, convention))
            .ToList();

        var seen = new Dictionary<string, Relation>(SqliteNameComparer.Instance);

        foreach (var relation in names)
        {
            if (!seen.TryGetValue(relation.Key, out var first))
            {
                seen.Add(relation.Key, relation);
                continue;
            }

            if (first.Definition == relation.Definition || first.IsOfTheSameTableName(relation))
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

        yield return Relation.InSchema(
            name,
            $"table of {entity.Name}",
            $"the table of '{entity.Name}'",
            entity,
            table.Table
        );

        if (
            table.Columns.Any(x => x.PrimaryKey)
            && constraints.All(x => x.Kind != ConstraintIrKind.PrimaryKey)
        )
        {
            yield return Relation.InSchema(
                name + "_pkey",
                $"key of {entity.Name}",
                $"the primary key of '{entity.Name}'",
                entity,
                table.Table
            );
        }

        for (var i = 0; i < constraints.Count; i++)
        {
            var constraint = constraints[i];
            var description = $"a constraint of '{entity.Name}'";

            yield return constraint.Kind switch
            {
                // The same index twice is one index.
                ConstraintIrKind.Unique => Relation.InSchema(
                    constraint.Name,
                    $"unique {entity.Name} {string.Join(",", constraint.Columns)}",
                    description,
                    entity,
                    table.Table
                ),
                ConstraintIrKind.PrimaryKey => Relation.InSchema(
                    constraint.Name,
                    $"key of {entity.Name}",
                    description,
                    entity,
                    table.Table
                ),
                _ => new Relation(
                    table.Table.Schema
                        + "\n"
                        + entity.Name
                        + "\n"
                        + ConstraintNames.AsStored(constraint.Name),
                    constraint.Name,
                    $"check {entity.Name} {i}",
                    description,
                    entity.Name,
                    name,
                    entity.NameLocation
                ),
            };
        }
    }

    private sealed record Relation(
        string Key,
        string Name,
        string Definition,
        string Description,
        string Entity,
        string Table,
        LocationInfo? Location
    )
    {
        public static Relation InSchema(
            string name,
            string definition,
            string description,
            EntityModel entity,
            TableRef table
        ) =>
            new(
                table.Schema + "\n" + ConstraintNames.AsStored(name),
                name,
                definition,
                description,
                entity.Name,
                table.Name,
                entity.NameLocation
            );

        // Two entities of one table name are ORM013, and so is all that follows from it.
        public bool IsOfTheSameTableName(Relation other) =>
            Entity != other.Entity && SqliteNameComparer.Instance.Equals(Table, other.Table);
    }
}
