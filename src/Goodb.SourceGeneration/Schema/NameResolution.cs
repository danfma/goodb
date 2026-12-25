using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>Build-time checks over resolved database names (FR-057).</summary>
internal static class NameResolution
{
    /// <summary>ORM116 for each member whose column is named like a system column of PostgreSQL.</summary>
    public static IEnumerable<DiagnosticInfo> FindSystemColumns(
        EntityModel entity,
        NamingConvention convention
    )
    {
        var values = entity.Properties.Select(x =>
            (
                Column: NamingConventions.Resolve(x.Name, x.NameOverride, convention),
                Location: x.NameLocation
            )
        );

        var references = EntityColumns
            .ToOne(entity)
            .Select(x =>
                (Column: EntityColumns.ForeignKeyColumn(x, convention), Location: x.NameLocation)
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
    /// column, ignoring the case of ASCII letters as SQLite does (FR-057, 027). Reported as ORM013.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> FindColumnCollisions(
        EntityModel entity,
        NamingConvention convention
    )
    {
        var values = entity.Properties.Select(x =>
            (Member: x.Name, Column: NamingConventions.Resolve(x.Name, x.NameOverride, convention))
        );

        var references = EntityColumns
            .ToOne(entity)
            .Select(x => (Member: x.Name, Column: EntityColumns.ForeignKeyColumn(x, convention)));

        var seen = new Dictionary<string, string>(SqliteNameComparer.Instance);

        foreach (var (member, column) in values.Concat(references))
        {
            if (seen.TryGetValue(column, out var firstMember))
            {
                yield return new DiagnosticInfo(
                    DiagnosticDescriptors.NameCollision,
                    null,
                    new EquatableArray<string>([entity.Name, firstMember, member, column])
                );
            }
            else
            {
                seen[column] = member;
            }
        }
    }
}
