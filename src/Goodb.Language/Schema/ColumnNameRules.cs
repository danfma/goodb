using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>Build-time checks over the column names of an entity (FR-057).</summary>
internal static class ColumnNameRules
{
    /// <summary>
    /// What is wrong with the column names of the entities that have a table, one of an inherited member told once,
    /// where it is written.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> Problems(
        IEnumerable<EntityModel> entities,
        ReferenceTargets targets,
        NamingConvention convention,
        TargetDatabase database
    ) =>
        InheritedProblems.ToldOnce(
            CollectionTables.Beside(
                entities.Where(x => !x.IsTemplate).Select(x => x.WithKeptColumns())
            ),
            x =>
                FindColumnCollisions(x, targets, convention, database)
                    .Concat(
                        database.IsSqliteAlone() ? [] : FindSystemColumns(x, targets, convention)
                    )
        );

    /// <summary>ORM116 for each member whose column is named like a system column of PostgreSQL.</summary>
    public static IEnumerable<DiagnosticInfo> FindSystemColumns(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        var values = entity.Properties.Select(x =>
            (Column: EntityColumns.ValueColumn(x, convention), Location: x.NameLocation)
        );

        var references = EntityColumns
            .ToOne(entity)
            .SelectMany(x =>
                targets
                    .ColumnsOf(entity, x, convention)
                    .Own()
                    .Select(part => (part.Column, Location: x.NameLocation))
            );

        return values
            .Concat(references)
            .Where(x => PostgreSqlRenderer.SystemColumns.Contains(x.Column))
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.SystemColumnName,
                x.Location,
                new EquatableArray<string>([x.Column, entity.Name])
            ));
    }

    /// <summary>
    /// Finds column name collisions within an entity: two members, values or to-one references, that come to one
    /// column, ignoring the case of ASCII letters as SQLite does (FR-057, 027), and what PostgreSQL would cut of a
    /// name where it may run (095). Reported as ORM013.
    /// </summary>
    private static IEnumerable<DiagnosticInfo> FindColumnCollisions(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        var values = entity.Properties.Select(x =>
            (
                Member: x.Name,
                Column: EntityColumns.ValueColumn(x, convention),
                Location: x.NameLocation
            )
        );

        var references = EntityColumns
            .ToOne(entity)
            .SelectMany(x =>
                targets
                    .ColumnsOf(entity, x, convention)
                    .Own()
                    .Select(part => (Member: x.Name, part.Column, Location: x.NameLocation))
            );

        // In the order they are written, so that the second of two members is the one reported.
        var members = values.Concat(references).OrderBy(x => x.Location?.TextSpan.Start ?? 0);

        var seen = new Dictionary<string, string>(SqliteNameComparer.Instance);

        foreach (var (member, column, location) in members)
        {
            var kept = ConstraintNames.AsKept(column, database);

            if (seen.TryGetValue(kept, out var firstMember))
            {
                yield return new DiagnosticInfo(
                    DiagnosticDescriptors.NameCollision,
                    location,
                    new EquatableArray<string>([entity.Name, firstMember, member, column])
                );
            }
            else
            {
                seen[kept] = member;
            }
        }
    }
}
